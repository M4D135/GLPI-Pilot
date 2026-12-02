using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

public sealed record RelaisDecisionResult(string Intent, double Confidence, string Backend);
public sealed record RelaisDecisionStatus(string Summary, IReadOnlyList<string> Devices, string Backend);

/// <summary>Local French read-intent classifier. Features and weights are shared by both inference paths.</summary>
public sealed class RelaisDecisionEngine : IDisposable
{
    internal const int Width = 512;
    internal static readonly string[] Labels = ["search", "read", "next", "solutions", "modules", "objects", "clarify"];
    private readonly string _folder;
    private readonly object _gate = new();
    private Model? _model;
    private readonly Func<string,CancellationToken,RelaisDecisionWorker?> _startNative;
    private RelaisDecisionWorker? _native;
    private bool _checkedNative, _npuFailed, _disposed;
    private string _lastBackend = "";
    private sealed record Model(float[] Weights, string Stamp);
    public RelaisDecisionEngine(string packRoot) : this(packRoot, RelaisDecisionWorker.ForPack) { }
    internal RelaisDecisionEngine(string packRoot, Func<string,CancellationToken,RelaisDecisionWorker?> startNative)
    { _folder = Path.GetFullPath(Path.Combine(packRoot, "decision")); _startNative = startNative; }

    public RelaisDecisionStatus Status()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var model = ReadModel(); var native = model is null ? null : Native(default);
            var (memory, devices) = RelaisDecisionHardware.Detect();
            if (native is not null) devices.AddRange(native.Devices.Where(d => d.StartsWith("NPU", StringComparison.Ordinal)));
            return new((memory + " " + (model is null ? "Modèle de décision absent ou invalide." : "Routeur d’intentions français disponible.")).Trim(),
                devices, model is null ? "Indisponible" : _lastBackend.Length > 0 ? _lastBackend : "En attente de la première inférence");
        }
    }

    public Task<RelaisDecisionResult> ClassifyAsync(string text, CancellationToken ct) => ClassifyAsync(text, "auto", ct);
    public Task<RelaisDecisionResult> ClassifyAsync(string text, string mode, CancellationToken ct)
    {
        if (mode is not ("cpu" or "auto" or "npu")) throw new InvalidDataException("Mode du routeur local inconnu.");
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4000) throw new InvalidDataException("Question vide ou trop longue pour le routeur.");
        return Task.Run(() =>
        {
            var features = Features(text);
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(_disposed, this);
                if (ReadModel() is not { } model) return new RelaisDecisionResult("", 0, "Indisponible");
                float[]? scores = null;
                if (mode != "cpu" && !_npuFailed && Native(ct) is { } native)
                {
                    try { scores = native.Infer(features, ct); }
                    catch (OperationCanceledException) { native.Dispose(); _native = null; _checkedNative = false; throw; }
                    catch (Exception e) when (WorkerError(e)) { _npuFailed = true; native.Dispose(); _native = null; }
                }
                var backend = scores is not null ? "NPU · OpenVINO" : mode == "npu" || _npuFailed && mode == "auto" ? "CPU · repli .NET" : "CPU · .NET";
                scores ??= CpuScores(model.Weights, features);
                ct.ThrowIfCancellationRequested();
                var max = scores.Max(); var top = Array.IndexOf(scores, max);
                var confidence = 1.0 / scores.Sum(x => Math.Exp((double)x - max));
                _lastBackend = backend;
                return new RelaisDecisionResult(confidence < 0.50 ? "clarify" : Labels[top], confidence, backend);
            }
        }, ct);
    }

    private static bool WorkerError(Exception e) => RelaisDecisionOpenVino.IsRuntimeError(e) || e is Win32Exception;

    private RelaisDecisionWorker? Native(CancellationToken ct)
    {
        if (_checkedNative) return _native;
        _checkedNative = true;
        try
        {
            var child = _startNative(_folder, ct);
            if (child is not null && child.Devices.Any(d => d.StartsWith("NPU", StringComparison.Ordinal))) _native = child;
            else child?.Dispose(); // CPU-only hosts retain no idle process.
        }
        catch (OperationCanceledException) { _checkedNative = false; throw; }
        catch (Exception e) when (WorkerError(e)) { _npuFailed = true; }
        return _native;
    }

    private Model? ReadModel()
    {
        var bin = Path.Combine(_folder,"intent.bin"); var xml = Path.Combine(_folder,"intent.xml"); var meta = Path.Combine(_folder,"intent.json");
        try
        {
            var files = new[] { new FileInfo(bin), new FileInfo(xml), new FileInfo(meta) };
            if (files.Any(f => !f.Exists) || files[0].Length != (Width + 1) * Labels.Length * 4
                || files[1].Length is < 64 or > 32768 || files[2].Length is < 20 or > 4096) return null;
            var stamp = string.Join("/", files.Select(f => f.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)));
            if (_model?.Stamp == stamp) return _model;
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(meta)); var data = manifest.RootElement;
            var bytes = File.ReadAllBytes(bin);
            if (bytes.Length != (Width + 1) * Labels.Length * 4 || data.GetProperty("version").GetInt32() != 1 || data.GetProperty("width").GetInt32() != Width
                || !data.GetProperty("labels").EnumerateArray().Select(e => e.GetString()).SequenceEqual(Labels)
                || !DigestMatches(bytes, data.GetProperty("binSha256").GetString())
                || !DigestMatches(File.ReadAllBytes(xml), data.GetProperty("xmlSha256").GetString())) return null;
            var weights = new float[bytes.Length/4];
            for (int i = 0; i < weights.Length; i++) weights[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(4*i,4));
            if (weights.Any(w => !float.IsFinite(w))) return null;
            _native?.Dispose(); _native = null; _checkedNative = false; _npuFailed = false; _lastBackend = "";
            return _model = new(weights, stamp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    private static bool DigestMatches(byte[] bytes, string? digest) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), digest, StringComparison.OrdinalIgnoreCase);

    internal static float[] CpuScores(float[] weights, float[] features)
    {
        int count = Labels.Length;
        var scores = weights.AsSpan(Width*count, count).ToArray();
        for (int i = 0; i < Width; i++)
            if (features[i] != 0)
                for (int j = 0; j < count; j++) scores[j] += features[i] * weights[i*count+j];
        return scores;
    }

    internal static float[] Features(string text)
    {
        var normal = new StringBuilder();
        foreach (var c in text.ToLowerInvariant().Replace("œ","oe",StringComparison.Ordinal).Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) normal.Append(c);
        var vector = new float[Width];
        void Add(string key, float weight)
        {
            uint hash = 2166136261;
            foreach (char c in key) hash = unchecked((hash ^ c) * 16777619);
            vector[hash % Width] += weight;
        }
        var previous = "";
        foreach (Match match in Regex.Matches(normal.ToString(), "[a-z]+|[0-9]+", RegexOptions.CultureInvariant))
        {
            var word = char.IsAsciiDigit(match.Value[0]) ? "num" : match.Value;
            Add("w:" + word, 2); var padded = "^" + word + "$";
            for (int j = 0; j+2 < padded.Length; j++) Add("c:" + padded.Substring(j, 3), 0.5f);
            if (previous.Length > 0) Add("b:" + previous + " " + word, 1);
            previous = word;
        }
        var norm = Math.Sqrt(vector.Sum(x => (double)x*x));
        if (norm > 0) for (int i = 0; i < vector.Length; i++) vector[i] = (float)(vector[i]/norm);
        return vector;
    }

    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; _native?.Dispose(); }
    }
}
