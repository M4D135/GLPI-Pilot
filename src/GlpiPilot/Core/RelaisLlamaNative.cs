using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace GlpiPilot.Core;

/// <summary>llama.cpp b13077 through the llama.dll of the pack, driven as llama-completion drives one request of
/// <see cref="RelaisLocalModel"/>: same prompt, tokens, batches, greedy choice under the grammar, stop rules and printed bytes.
/// A plain request keeps the prompt, the tokens and the greedy choice, and answers with what the model writes alone. The model of the
/// search by meaning is loaded beside the language model when vectors are asked for, never instead of it.</summary>
internal sealed class RelaisLlamaNative : IRelaisLlamaEngine, IDisposable
{
    // include/llama.h at b13077. The ABI check of the Windows CI compares their size and defaults with the shipped llama.dll.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ModelParams
    {
        public IntPtr Devices, TensorBuftOverrides;
        public int NGpuLayers, SplitMode, LoadMode, LazyMode, MainGpu;
        public IntPtr TensorSplit, ProgressCallback, ProgressCallbackUserData, KvOverrides;
        public byte VocabOnly, CheckTensors, UseExtraBufts, NoHost, NoAlloc, LoadMtp;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ContextParams
    {
        public uint NCtx, NBatch, NUbatch, NSeqMax, NRsSeq, NOutputsMax, NOutputsMaxPerSeq;
        public int NThreads, NThreadsBatch, CtxType, RopeScalingType, PoolingType, AttentionType, FlashAttnType;
        public float RopeFreqBase, RopeFreqScale, YarnExtFactor, YarnAttnFactor, YarnBetaFast, YarnBetaSlow;
        public uint YarnOrigCtx;
        public IntPtr CbEval, CbEvalUserData;
        public int TypeK, TypeV;
        public nuint MoeCacheSize;
        public float MoeCacheCpuShare;
        public IntPtr AbortCallback, AbortCallbackData;
        public byte Embeddings, OffloadKqv, NoPerf, OpOffload, SwaFull, KvUnified;
        public IntPtr Samplers;
        public nuint NSamplers;
        public IntPtr CtxOther;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerfData { public double StartMs, LoadMs, PromptMs, EvalMs; public int PromptTokens, EvalRuns, Reused, ReallocsSame, ReallocsDiff; }
    [StructLayout(LayoutKind.Sequential)] private struct TokenData { public int Id; public float Logit, P; }
    [StructLayout(LayoutKind.Sequential)] private struct TokenArray { public IntPtr Data; public nuint Size; public long Selected; public byte Sorted; }
    [StructLayout(LayoutKind.Sequential)] private struct ChatMessage { public IntPtr Role, Content; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Run();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Make();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void LogCallback(int level, IntPtr text, IntPtr user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void LogSet(LogCallback callback, IntPtr user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void LoadBackends([MarshalAs(UnmanagedType.LPUTF8Str)] string folder);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ModelParams ModelDefaults();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ContextParams ContextDefaults();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr LoadModelFn([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ModelParams parameters);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr InitContext(IntPtr model, ContextParams parameters);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Release(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Handle(IntPtr owner);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint ContextSize(IntPtr context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int MetaValue(IntPtr model, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, byte[] buffer, nuint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Template(IntPtr model, IntPtr name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ApplyTemplate(IntPtr template, ChatMessage[] chat, nuint count, [MarshalAs(UnmanagedType.U1)] bool assistant, byte[] buffer, int length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Tokenize(IntPtr vocab, byte[] text, int length, int[] tokens, int capacity, [MarshalAs(UnmanagedType.U1)] bool special, [MarshalAs(UnmanagedType.U1)] bool parseSpecial);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Piece(IntPtr vocab, int token, byte[] buffer, int length, int strip, [MarshalAs(UnmanagedType.U1)] bool special);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)] private delegate bool TokenTest(IntPtr vocab, int token);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Count(IntPtr vocab);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Special(IntPtr vocab); // llama_vocab_bos, llama_vocab_eos, llama_vocab_sep
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)] private delegate bool AddSpecial(IntPtr vocab); // llama_vocab_get_add_bos, _eos, _sep
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint Outputs(IntPtr model); // llama_model_n_cls_out
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Suppressed(IntPtr vocab, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void MemoryClear(IntPtr memory, [MarshalAs(UnmanagedType.U1)] bool data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AddToken(IntPtr batch, int sequence, int token);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)] private delegate bool SetPosition(IntPtr batch, int index, int[] position);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)] private delegate bool SetOutput(IntPtr batch, int index, [MarshalAs(UnmanagedType.U1)] bool value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ProcessFn(IntPtr context, int type, IntPtr batch);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Logits(IntPtr context, int index); // also llama_get_embeddings_seq
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate PerfData Perf(IntPtr context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr ChainInit(byte noPerf); // llama_sampler_chain_params is one bool
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ChainAdd(IntPtr chain, IntPtr sampler);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr TopK(int k);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Probability(float p, nuint keep);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Temperature(float value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Distribution(uint seed);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Penalties(int vocabulary, int last, float repeat, float frequency, float presence);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Grammar(IntPtr vocab, [MarshalAs(UnmanagedType.LPUTF8Str)] string grammar, [MarshalAs(UnmanagedType.LPUTF8Str)] string root);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Apply(IntPtr sampler, ref TokenArray candidates);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Accept(IntPtr sampler, int token);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int PositionMax(IntPtr memory, int sequence);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nuint StateSize(IntPtr context, int sequence);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nuint StateCopy(IntPtr context, byte[] state, nuint size, int sequence);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)] private delegate bool AbortCheck(IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void AbortSet(IntPtr context, AbortCheck check, IntPtr data);

    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);
    [DllImport("kernel32.dll", EntryPoint = "SetDllDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDllDirectory(string path);

    /// <summary>Every export the engine binds, from llama.dll then ggml.dll.</summary>
    internal static readonly string[] Exports = ["llama_log_set", "llama_backend_init", "llama_model_default_params", "llama_context_default_params",
        "llama_model_load_from_file", "llama_model_free", "llama_init_from_model", "llama_free", "llama_n_ctx", "llama_model_get_vocab", "llama_get_memory",
        "llama_model_meta_val_str", "llama_model_chat_template", "llama_chat_apply_template", "llama_tokenize", "llama_token_to_piece", "llama_vocab_is_eog",
        "llama_vocab_n_tokens", "llama_vocab_get_suppress_tokens", "llama_memory_clear", "llama_batch_ext_init", "llama_batch_ext_free", "llama_batch_ext_clear",
        "llama_batch_ext_add_token", "llama_batch_ext_set_pos", "llama_batch_ext_set_output_logits", "llama_process", "llama_get_logits_ith",
        "llama_perf_context", "llama_perf_context_reset", "llama_synchronize", "llama_sampler_chain_init", "llama_sampler_chain_add", "llama_sampler_init_top_k",
        "llama_sampler_init_greedy", "llama_sampler_init_top_p", "llama_sampler_init_min_p", "llama_sampler_init_temp", "llama_sampler_init_dist", "llama_sampler_init_penalties", "llama_sampler_init_grammar", "llama_sampler_apply", "llama_sampler_accept", "llama_sampler_free", "llama_set_abort_callback",
        "llama_sampler_clone", "llama_vocab_eos", "llama_memory_seq_pos_max", "llama_state_seq_get_size", "llama_state_seq_get_data", "llama_state_seq_set_data",
        "llama_get_embeddings_seq", "llama_model_n_embd",
        // Bound with the reranker, on its first load only: a llama.dll that predates them must not stop the resident engine.
        "llama_vocab_bos", "llama_vocab_sep", "llama_vocab_get_add_bos", "llama_vocab_get_add_eos",
        "llama_vocab_get_add_sep", "llama_model_n_cls_out"];
    internal const string BackendExport = "ggml_backend_load_all_from_path";
    /// <summary>The memory of the computer, as a place for weights: ggml-base.dll gives it.</summary>
    internal const string ComputerMemoryExport = "ggml_backend_cpu_buffer_type";
    private const int IntegratedChip = 2, LazyTables = 2, FlashAttentionOff = 0; // GGML_BACKEND_DEVICE_TYPE_IGPU, LLAMA_LAZY_MODE_ON, LLAMA_FLASH_ATTN_TYPE_DISABLED
    private const int EncodeProcess = 0, DecodeProcess = 1; // LLAMA_PROCESS_TYPE_ENCODE, LLAMA_PROCESS_TYPE_DECODE
    /// <summary>The tokens of a text that its vector represents: the context of the search by meaning.</summary>
    internal const int VectorTokens = 512;
    // One reranked pair: the question is cut to a bounded part, the passage to what is left, so the pair always fits and no
    // context shift silently drops half of it. Four tokens are left for BOS, EOS and SEP.
    internal const int RankContextTokens = 1024, RankQuestionTokens = 256, RankSpecialTokens = 4;
    // LLAMA_POOLING_TYPE_RANK (include/llama.h:184): llama_get_embeddings_seq then gives the score of the sequence.
    internal const int RankPoolingType = 4;
    /// <summary>One score takes four bytes in the reply of the worker, one float.</summary>
    internal const int ScoreBytes = 4;

    // Snapshots of declared constant heads. Qwen3.5 mixes attention with recurrent layers whose state cannot be cut at a
    // position, so a head is kept whole: llama_state_seq_get_data after its last token.
    internal const int MaxSnapshots = 8;
    internal const long MaxSnapshotBytes = 512L * 1024 * 1024;
    // Where the declared text ends in a rendered prompt. The application never writes these control characters.
    private const string StableEnd = "\u0001\u0002\u0003";

    private static readonly LogCallback Silent = (_, _, _) => { }; // Diagnostics may quote the request: none is written.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FindDevice([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DeviceMemory(IntPtr device, out nuint free, out nuint total);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DeviceKind(IntPtr device);
    private readonly IntPtr _cudaDevice, _chip, _computerMemory;
    private readonly bool _sharedMemory;
    private readonly DeviceMemory? _deviceMemory;
    private readonly IntPtr _llama;
    private readonly ModelDefaults _modelDefaults; private readonly ContextDefaults _contextDefaults;
    private readonly LoadModelFn _loadModel; private readonly InitContext _initContext;
    private readonly Release _freeModel, _freeContext, _freeBatch, _clearBatch, _freeSampler, _resetPerf, _synchronize;
    private readonly Handle _vocabOf, _memoryOf, _batchInit; private readonly Make _greedy;
    private readonly ContextSize _contextSize; private readonly MetaValue _meta; private readonly Template _template; private readonly ApplyTemplate _applyTemplate;
    private readonly Tokenize _tokenize; private readonly Piece _piece; private readonly TokenTest _isEog; private readonly Count _vocabSize; private readonly Suppressed _suppressed;
    private readonly MemoryClear _clearMemory; private readonly AddToken _addToken; private readonly SetPosition _setPosition; private readonly SetOutput _setOutput;
    private readonly ProcessFn _process; private readonly Logits _logitsOf, _vectorOf; private readonly Perf _perf; private readonly Count _vectorSize;
    private readonly ChainInit _chainInit; private readonly ChainAdd _chainAdd; private readonly TopK _topK; private readonly Grammar _grammarInit;
    private readonly Apply _apply; private readonly Accept _accept; private readonly Handle _cloneSampler; private readonly Special _endToken;
    // One token for each character that a fixed part of a grammar is made of, with a few others as witnesses, and the end of the text.
    private (int Token, char Text)[] _probes = [];
    private readonly Probability _topP, _minP;
    private readonly Temperature _temperature; private readonly Distribution _distribution; private readonly Penalties _penalties;
    private int _legacyTopK = 40;
    private readonly PositionMax _positionMax; private readonly StateSize _stateSize; private readonly StateCopy _getState, _setState;
    private readonly AbortSet _setAbort;
    // Called by the CPU backend between the nodes of a graph, on the thread that decodes: a cancellation stops a long prompt read
    // without waiting for the end of its micro-batch. Kept in a field: native code holds a pointer to it.
    private readonly AbortCheck _abortCheck;
    private CancellationToken _cancel;

    private string? _weights;
    private IntPtr _model, _vocab, _chain, _context, _batch, _grammar;
    private string? _refusal;
    private (int, int, int, int) _settings;
    private int _contextTokens, _vocabTokens;
    private float[] _logits = [];
    private TokenData[] _candidates = [];
    private GCHandle _pinned;
    private readonly RelaisHeadCache _snapshots = new(MaxSnapshots, MaxSnapshotBytes);
    // The model of the search by meaning, with a context of its own.
    private string? _vectorWeights;
    private IntPtr _vectorModel, _vectorContext, _vectorBatch;
    private int _vectorThreads;
    // The reranker, loaded beside the two others: never two copies of the language model, but three weights may be resident.
    private string? _rankWeights;
    private IntPtr _rankModel, _rankVocab, _rankContext, _rankBatch;
    private int _rankThreads;
    private RankSpecials _rankSpecials;

    /// <summary>The special tokens of the loaded reranker and what it asks for; read once per load.</summary>
    private readonly record struct RankSpecials(int Bos, int Eos, int Sep, bool AddBos, bool AddEos, bool AddSep);

    /// <summary>graphics names the folder that holds the Vulkan library alone: the three models then go to the graphics chip, whatever
    /// it is when anyChip is set.</summary>
    internal RelaisLlamaNative(string bin, bool cuda = false, string? graphics = null, bool anyChip = false)
    {
        bin = Path.GetFullPath(bin);
        var library = Path.Combine(bin, "llama.dll");
        if (!File.Exists(library)) throw new FileNotFoundException("Bibliothèque llama.cpp absente.");
        // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS: ggml.dll and ggml-base.dll come from the pack.
        _llama = OperatingSystem.IsWindows() ? LoadLibraryEx(library, IntPtr.Zero, 0x1100) : NativeLibrary.Load(library);
        if (_llama == IntPtr.Zero) throw new DllNotFoundException("Le moteur llama.cpp local ne peut pas être chargé.");
        var ggml = OperatingSystem.IsWindows() ? LoadLibraryEx(Path.Combine(bin, "ggml.dll"), IntPtr.Zero, 0x1100) : NativeLibrary.Load(Path.Combine(bin, "ggml.dll"));
        if (ggml == IntPtr.Zero) throw new DllNotFoundException("Le moteur llama.cpp local ne peut pas être chargé.");
        _modelDefaults = Function<ModelDefaults>("llama_model_default_params"); _contextDefaults = Function<ContextDefaults>("llama_context_default_params");
        _loadModel = Function<LoadModelFn>("llama_model_load_from_file"); _initContext = Function<InitContext>("llama_init_from_model");
        _freeModel = Function<Release>("llama_model_free"); _freeContext = Function<Release>("llama_free"); _freeBatch = Function<Release>("llama_batch_ext_free");
        _clearBatch = Function<Release>("llama_batch_ext_clear"); _freeSampler = Function<Release>("llama_sampler_free"); _resetPerf = Function<Release>("llama_perf_context_reset");
        _synchronize = Function<Release>("llama_synchronize");
        _vocabOf = Function<Handle>("llama_model_get_vocab"); _memoryOf = Function<Handle>("llama_get_memory"); _batchInit = Function<Handle>("llama_batch_ext_init");
        _contextSize = Function<ContextSize>("llama_n_ctx"); _meta = Function<MetaValue>("llama_model_meta_val_str");
        _template = Function<Template>("llama_model_chat_template"); _applyTemplate = Function<ApplyTemplate>("llama_chat_apply_template");
        _tokenize = Function<Tokenize>("llama_tokenize"); _piece = Function<Piece>("llama_token_to_piece"); _isEog = Function<TokenTest>("llama_vocab_is_eog");
        _vocabSize = Function<Count>("llama_vocab_n_tokens"); _suppressed = Function<Suppressed>("llama_vocab_get_suppress_tokens");
        _clearMemory = Function<MemoryClear>("llama_memory_clear"); _addToken = Function<AddToken>("llama_batch_ext_add_token");
        _setPosition = Function<SetPosition>("llama_batch_ext_set_pos"); _setOutput = Function<SetOutput>("llama_batch_ext_set_output_logits");
        _process = Function<ProcessFn>("llama_process"); _logitsOf = Function<Logits>("llama_get_logits_ith"); _perf = Function<Perf>("llama_perf_context");
        _chainInit = Function<ChainInit>("llama_sampler_chain_init"); _chainAdd = Function<ChainAdd>("llama_sampler_chain_add"); _topK = Function<TopK>("llama_sampler_init_top_k");
        _greedy = Function<Make>("llama_sampler_init_greedy");
        _topP = Function<Probability>("llama_sampler_init_top_p"); _minP = Function<Probability>("llama_sampler_init_min_p");
        _temperature = Function<Temperature>("llama_sampler_init_temp"); _distribution = Function<Distribution>("llama_sampler_init_dist");
        _penalties = Function<Penalties>("llama_sampler_init_penalties");
        _grammarInit = Function<Grammar>("llama_sampler_init_grammar"); _apply = Function<Apply>("llama_sampler_apply"); _accept = Function<Accept>("llama_sampler_accept");
        _cloneSampler = Function<Handle>("llama_sampler_clone"); _endToken = Function<Special>("llama_vocab_eos");
        _positionMax = Function<PositionMax>("llama_memory_seq_pos_max"); _stateSize = Function<StateSize>("llama_state_seq_get_size");
        _getState = Function<StateCopy>("llama_state_seq_get_data"); _setState = Function<StateCopy>("llama_state_seq_set_data");
        _setAbort = Function<AbortSet>("llama_set_abort_callback");
        _vectorOf = Function<Logits>("llama_get_embeddings_seq"); _vectorSize = Function<Count>("llama_model_n_embd");
        _abortCheck = _ => _cancel.IsCancellationRequested;
        var log = Function<LogSet>("llama_log_set");
        log(Silent, IntPtr.Zero);
        // ggml loads each backend with a plain LoadLibraryW. llama-completion finds libomp.dll beside its executable;
        // this worker runs from the application folder, so the pack folder comes right after it.
        if (OperatingSystem.IsWindows() && !SetDllDirectory(bin)) throw new DllNotFoundException("Le moteur llama.cpp local ne peut pas être chargé.");
        // llama-completion loads the backends of its own folder: the CPU variant chosen for this processor, then the others.
        var loadBackends = Marshal.GetDelegateForFunctionPointer<LoadBackends>(NativeLibrary.GetExport(ggml, BackendExport));
        loadBackends(bin);
        var chip = new RelaisGraphicsRuntime.Evidence();
        if (graphics is not null)
        {
            // The library describes each chip it finds in one fixed line, before any request exists.
            LogCallback watch = (_, text, _) => { if (text != IntPtr.Zero) chip.Read(Marshal.PtrToStringUTF8(text) ?? ""); };
            log(watch, IntPtr.Zero);
            try { loadBackends(Path.GetFullPath(graphics)); }
            finally { log(Silent, IntPtr.Zero); GC.KeepAlive(watch); }
        }
        Function<Run>("llama_backend_init")();
        if (!cuda && graphics is null) return;
        var device = Marshal.GetDelegateForFunctionPointer<FindDevice>(NativeLibrary.GetExport(ggml, "ggml_backend_dev_by_name"))(cuda ? RelaisCudaRuntime.Device : RelaisGraphicsRuntime.Device);
        if (device == IntPtr.Zero) throw new InvalidOperationException(cuda ? "CUDA0 introuvable." : "Aucune puce graphique utilisable.");
        var ggmlBase = LoadLibraryEx(Path.Combine(bin, "ggml-base.dll"), IntPtr.Zero, 0x1100);
        if (ggmlBase == IntPtr.Zero) throw new DllNotFoundException("Bibliothèque ggml-base absente.");
        _deviceMemory = Marshal.GetDelegateForFunctionPointer<DeviceMemory>(NativeLibrary.GetExport(ggmlBase, "ggml_backend_dev_memory"));
        _computerMemory = Marshal.GetDelegateForFunctionPointer<Make>(NativeLibrary.GetExport(ggmlBase, ComputerMemoryExport))();
        if (cuda) { _cudaDevice = device; return; }
        if (!anyChip && !chip.MatrixCores) throw new PlatformNotSupportedException("Cette puce graphique n’a pas d’unités de calcul matriciel.");
        _chip = device;
        _sharedMemory = Marshal.GetDelegateForFunctionPointer<DeviceKind>(NativeLibrary.GetExport(ggmlBase, "ggml_backend_dev_type"))(device) == IntegratedChip;
    }

    private T Function<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_llama, name));
    // For the ABI check: the defaults as this engine receives them, and the sizes of every structure crossing the boundary.
    internal ModelParams ModelDefaultsValue => _modelDefaults();
    // The defaults, without the weight buffers that this version cannot release on a processor with matrix tiles.
    private ModelParams ModelSettings()
    {
        var parameters = _modelDefaults();
        if (RelaisDecisionHardware.MatrixTiles) parameters.UseExtraBufts = 0;
        return parameters;
    }
    internal ContextParams ContextDefaultsValue => _contextDefaults();
    internal static int[] Sizes => [Marshal.SizeOf<ModelParams>(), Marshal.SizeOf<ContextParams>(), Marshal.SizeOf<PerfData>(),
        Marshal.SizeOf<TokenData>(), Marshal.SizeOf<TokenArray>(), Marshal.SizeOf<ChatMessage>()];
    internal static bool IsRuntimeError(Exception e) => e is InvalidOperationException or IOException or UnauthorizedAccessException
        or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or InvalidDataException;

    /// <summary>A cancellation stops the request at its next graph node or token and answers "cancelled": the model, the context
    /// and the snapshots stay for the next request, and Clear forgets the rest.</summary>
    public RelaisLlamaReply Generate(RelaisLlamaRequest request, Action<byte[]> piece, Action<byte[]> thought, CancellationToken cancel)
    {
        _cancel = cancel;
        try
        {
            if (_cudaDevice != IntPtr.Zero && (request.Texts != null || request.Passages != null))
                return new("declined", []);
            if (request.Texts is { } texts) return Vectors(request, texts);
            if (request.Passages is { } passages) return Rank(request, request.Question ?? "", passages);
            return Answer(request, piece, thought) with { Cuda = _cudaDevice != IntPtr.Zero, Graphics = _chip != IntPtr.Zero };
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return new("cancelled", []); }
        finally { _cancel = default; }
    }

    private RelaisLlamaReply Answer(RelaisLlamaRequest request, Action<byte[]> piece, Action<byte[]> thought)
    {
        var clock = Stopwatch.StartNew();
        FreeGrammar(); // the grammar of an earlier request never filters this one, even if Clear was skipped
        int leftover = _context == IntPtr.Zero ? 0 : _positionMax(_memoryOf(_context), 0) + 1;
        bool loaded = false, prepared = false;
        if (!string.Equals(_weights, request.Weights, StringComparison.Ordinal))
        {
            Unload();
            if (!TryLoadModel(request.Weights)) return new("declined", [], AllocationFailed: true, NeededBytes: _needed, FreeBytes: _free);
            loaded = true;
        }
        if (_refusal is not null) { Unload(); return new("unsupported", []); }
        ConfigureSampling(request.Sampling);
        var settings = (request.Threads, request.BatchThreads, request.Batch, request.MicroBatch);
        if (_context == IntPtr.Zero || _settings != settings) { CreateContext(settings); prepared = true; }
        // Publish each model's key only after its chip check has completed.
        if (loaded && _chip != IntPtr.Zero) VerifyWriting();
        _weights = request.Weights;
        double loading = loaded || prepared ? clock.Elapsed.TotalMilliseconds : 0;
        _cancel.ThrowIfCancellationRequested();
        var prompt = Prompt(request);
        if (prompt is null) { Unload(); return new("unsupported", []); }
        var tokens = Tokens(prompt, special: true);
        // llama-completion refuses a longer prompt with exit code 1: the short process gives that error.
        if (tokens.Length == 0 || tokens.Length > _contextTokens - 4) return new("declined", []);
        if (request.Grammar is not null)
        {
            _grammar = _grammarInit(_vocab, request.Grammar, "root");
            if (_grammar == IntPtr.Zero) throw new InvalidDataException("Grammaire du moteur résident illisible.");
        }
        _clearMemory(_memoryOf(_context), true);
        _resetPerf(_context);
        double reading = clock.Elapsed.TotalMilliseconds;
        var head = Resume(request, prompt, tokens);
        // Read for the first time, the constant head counts in the tokens of this prompt: its time does too.
        reading = head.Reused > 0 ? 0 : clock.Elapsed.TotalMilliseconds - reading - head.Ms;
        var said = Complete(tokens, head.Start, request, clock, piece, thought);
        if (said.Full) return new("context-full", []);
        var perf = _perf(_context);
        // What the grammar imposed is read several tokens at a time: the engine would count it with the prompt.
        if (request.Plain) perf = perf with { PromptTokens = tokens.Length - head.Reused, PromptMs = said.ReadMs + reading, EvalRuns = said.Tokens, EvalMs = said.WriteMs };
        // Stopped by its limit, a text is given for what it is: whoever asked decides whether what is whole of it is worth something.
        return new(said.Limited ? "token-limit" : "ok", request.Plain ? said.Output.ToArray() : Printed(said.Output), loaded, Math.Round(loading, 1), perf.PromptTokens, Math.Round(perf.PromptMs, 2), perf.EvalRuns,
            Math.Round(perf.EvalMs, 2), Math.Round(said.FirstMs, 1), head.Reused, head.Snapshot?.State.LongLength ?? 0, head.Snapshot?.Hash ?? 0, leftover, Math.Round(head.Ms, 1),
            ThoughtTokens: said.Thought, ThoughtCut: said.Cut, Preference: said.Preference);
    }

    /// <summary>Forgets the request: working sequence, grammar state, batch, the logits of its last token and its pending counters.
    /// Snapshots of constant heads stay.</summary>
    public void Clear()
    {
        FreeGrammar();
        // Penalty history contains request tokens too; only explicitly declared prefix snapshots may survive a turn.
        if (_chain != IntPtr.Zero) { _freeSampler(_chain); _chain = IntPtr.Zero; }
        if (_context != IntPtr.Zero)
        {
            // An aborted decode leaves its tokens queued in the counters of llama.cpp, which llama_perf_context_reset keeps: the
            // next request would count them, with the time since, as prompt read. Synchronizing settles them now.
            _synchronize(_context);
            _clearMemory(_memoryOf(_context), true);
        }
        if (_batch != IntPtr.Zero) _clearBatch(_batch);
        if (_vectorContext != IntPtr.Zero) { _synchronize(_vectorContext); _clearBatch(_vectorBatch); }
        if (_rankContext != IntPtr.Zero) { _synchronize(_rankContext); _clearBatch(_rankBatch); }
        Array.Clear(_logits); Array.Clear(_candidates);
    }

    private void FreeGrammar()
    {
        if (_grammar != IntPtr.Zero) { _freeSampler(_grammar); _grammar = IntPtr.Zero; }
    }

    // Puts the reusable part of the declared head in the working sequence: from its snapshot, or decoded and then kept. Only the
    // tokens of that head are in the sequence when a snapshot is taken, so its state depends on application constants alone.
    private (int Start, int Reused, RelaisHeadCache.Snapshot? Snapshot, double Ms) Resume(RelaisLlamaRequest request, byte[] prompt, int[] tokens)
    {
        if (StableTokens(request, prompt) is not { } stable) return (0, 0, null, 0);
        // The batches of llama-completion only matter where its output is reproduced.
        int start = request.Plain ? Reusable(tokens, stable, 1, 1) : Reusable(tokens, stable, request.Batch, request.MicroBatch, token => _isEog(_vocab, token));
        if (start == 0) return (0, 0, null, 0);
        var memory = _memoryOf(_context);
        var key = tokens[..start];
        var watch = new Stopwatch();
        if (_snapshots.Find(key) is { } found)
        {
            watch.Start();
            if (_setState(_context, found.State, (nuint)found.State.Length, 0) != (nuint)found.State.Length || _positionMax(memory, 0) != start - 1)
                throw new InvalidOperationException("L’état gardé du moteur local n’a pas pu être relu.");
            return (start, start, found, watch.Elapsed.TotalMilliseconds);
        }
        // The prompt chunks of llama-completion, the last one cut where the rest of the prompt resumes.
        for (int from = 0; from < start; from += request.Batch) Decode(key.AsSpan(from, Math.Min(request.Batch, start - from)), from);
        if (_positionMax(memory, 0) != start - 1) throw new InvalidOperationException("Le moteur local n’a pas lu la tête constante de la demande.");
        watch.Start();
        ulong size = _stateSize(_context, 0);
        if (size == 0 || size > MaxSnapshotBytes) return (start, 0, null, watch.Elapsed.TotalMilliseconds);
        var state = new byte[size];
        if (_getState(_context, state, (nuint)state.Length, 0) != (nuint)state.Length) throw new InvalidOperationException("L’état du moteur local n’a pas pu être copié.");
        return (start, 0, _snapshots.Add(key, state), watch.Elapsed.TotalMilliseconds);
    }

    /// <summary>How many tokens a snapshot may hold: the common head of the prompt and of the constant text tokenized alone, so a
    /// merge across their boundary stays out, cut down to a micro-batch boundary of llama-completion, which reads a prompt from its
    /// first token in -b chunks of -ub micro-batches. The resumed prompt then meets the same micro-batches. One token is left to read.
    /// llama-completion ends after a chunk whose last token ends generation, without reading it: that chunk is left to read, so the
    /// request ends there too.</summary>
    internal static int Reusable(ReadOnlySpan<int> prompt, ReadOnlySpan<int> stable, int batch, int microBatch, Func<int, bool>? endsGeneration = null)
    {
        int common = prompt[..Math.Max(prompt.Length - 1, 0)].CommonPrefixLength(stable);
        int chunk = common / batch * batch;
        int start = chunk + (common - chunk) / microBatch * microBatch;
        for (int end = batch; endsGeneration is not null && end <= start; end += batch)
            if (endsGeneration(prompt[end - 1])) return end - batch;
        return start;
    }

    // The rendered prompt up to the end of the declared head, tokenized alone. Null when the declaration is not the exact head of
    // the prompt, or when the rendering does not start the same way: nothing is kept then.
    private int[]? StableTokens(RelaisLlamaRequest request, byte[] prompt)
    {
        if (request.Stable is not { } stable || stable.Length == 0 && !request.Plain || !request.Prompt.StartsWith(stable, StringComparison.Ordinal)) return null;
        var marked = Prompt(request with { Prompt = stable + StableEnd });
        int end = marked is null ? -1 : marked.AsSpan().LastIndexOf(Encoding.UTF8.GetBytes(StableEnd));
        if (end <= 0 || !prompt.AsSpan().StartsWith(marked.AsSpan(0, end))) return null;
        return Tokens(marked![..end], special: true);
    }

    // Room for the weights, the context and the calculation. The chip of a laptop takes its memory from the computer's, for good while
    // the model is loaded. A card has its own: it can leave the experts of some layers to the computer, which then calculates them.
    private const long ContextRoom = 512L << 20;
    // What the two models of the search take on a card, their calculation included.
    private const long RankRoom = 900L << 20, VectorRoom = 500L << 20;
    // What the last model refused asked for, and what was free: the application tells them.
    private long _needed, _free;

    /// <summary>How many layers leave their experts to the computer, none for most models. Null when the model does not fit.</summary>
    private int? ExpertsOutside(IntPtr device, RelaisWeightsLayout layout, long kept, bool splits)
    {
        _deviceMemory!(device, out var free, out _);
        int? layers = splits ? layout.ExpertLayersOutside((long)free - kept) : layout.Chip <= (long)free - kept ? 0 : null;
        if (layers is null) { (_needed, _free) = (layout.Chip - (splits ? layout.Experts.Sum() : 0) + kept, (long)free); return null; }
        long host = layout.Memory + layout.Experts.Take(layers.Value).Sum() + (device == _chip && _sharedMemory ? layout.Chip : 0);
        var memory = RelaisDecisionHardware.Memory();
        // Only what stays in the memory of the computer matters there: a model held whole by a card leaves it alone.
        if (!_sharedMemory && layers == 0 || RelaisDecisionHardware.HasMemory(memory, host + RelaisGraphicsRuntime.HostMargin)) return layers;
        (_needed, _free) = (host + RelaisGraphicsRuntime.HostMargin, memory.Available);
        return null;
    }

    private int? ExpertsOutsideChip(RelaisWeightsLayout layout)
    {
        // The search keeps its place on a card: it reads the tickets there far faster than on the processor, for the experts of a few
        // more layers left to the computer.
        bool splits = !_sharedMemory && layout.Experts.Count > 0;
        return ExpertsOutside(_chip, layout, ContextRoom + (splits ? ((long)RelaisCudaRuntime.ReserveMiB << 20)
            + (_rankModel == IntPtr.Zero ? RankRoom : 0) + (_vectorModel == IntPtr.Zero ? VectorRoom : 0) : 0), splits);
    }

    // Every layer on the device, less the experts of the first ones where they do not hold. The lookup tables of Qwen4, two thirds of
    // its files, stay on the disk and are read as they are needed. The processor does so by itself, the chip only when asked: it read
    // them whole first, two minutes instead of twelve seconds.
    private IntPtr LoadOn(IntPtr device, string weights, int expertsOutside = 0)
    {
        var parameters = ModelSettings();
        var devices = GCHandle.Alloc(new[] { device, IntPtr.Zero }, GCHandleType.Pinned);
        // llama_model_tensor_buft_override: a pattern and the memory that receives what it names, up to an empty pattern.
        var pattern = Marshal.StringToCoTaskMemUTF8(ExpertPattern(expertsOutside));
        var overrides = GCHandle.Alloc(new[] { pattern, _computerMemory, IntPtr.Zero, IntPtr.Zero }, GCHandleType.Pinned);
        try
        {
            parameters.NGpuLayers = -1; parameters.LazyMode = LazyTables;
            parameters.Devices = devices.AddrOfPinnedObject();
            if (expertsOutside > 0) parameters.TensorBuftOverrides = overrides.AddrOfPinnedObject();
            return _loadModel(weights, parameters);
        }
        finally { devices.Free(); overrides.Free(); Marshal.FreeCoTaskMem(pattern); }
    }

    /// <summary>The experts of the first layers, as llama.cpp names them (llm_ffn_exps_block_regex of common/common.h).</summary>
    internal static string ExpertPattern(int layers) => @"^blk\.(" + string.Join('|', Enumerable.Range(0, layers)) + @")\.ffn_(up|down|gate|gate_up)_exps";

    // The two small models of the search: on the chip where they fit, else on the processor beside it.
    private IntPtr LoadSearch(string weights, out bool chip)
    {
        chip = _chip != IntPtr.Zero && ExpertsOutsideChip(RelaisWeightsLayout.Read(weights)) is not null;
        if (chip) return LoadOn(_chip, weights);
        var parameters = ModelSettings();
        parameters.NGpuLayers = 0;
        return _loadModel(weights, parameters);
    }

    // A driver that calculates wrongly reports nothing. Each model answers something known first: the next letter here, the closer of
    // two texts for the search. Any other answer ends this engine, and the processor takes over.
    private static InvalidOperationException WrongChip() => new("La puce graphique ne calcule pas juste.");
    private void VerifyWriting()
    {
        var memory = _memoryOf(_context);
        _clearMemory(memory, true);
        Decode(Tokens("a b c d e f g h i j"u8.ToArray(), special: true), 0);
        var logits = _logitsOf(_context, -1);
        if (logits == IntPtr.Zero) throw WrongChip();
        Marshal.Copy(logits, _logits, 0, _vocabTokens);
        int best = 0;
        for (int i = 1; i < _vocabTokens; i++) if (_logits[i] > _logits[best]) best = i;
        if (Encoding.UTF8.GetString(PieceOf(best, special: false)).Trim() != "k") throw WrongChip();
        _clearMemory(memory, true);
    }
    private const string KnownQuestion = "L’imprimante n’imprime plus", KnownAnswer = "Imprimante bloquée : plus aucune impression ne sort", KnownOther = "Demande de congés pour le mois d’août";

    private bool TryLoadModel(string weights)
    {
        var parameters = ModelSettings();
        parameters.NGpuLayers = 0;
        if (_chip != IntPtr.Zero)
        {
            var layout = RelaisWeightsLayout.Read(weights);
            var outside = ExpertsOutsideChip(layout);
            // The small models give their place to this one, and come back where there is room left.
            if (outside is null) { UnloadVectors(); UnloadRank(); outside = ExpertsOutsideChip(layout); }
            if (outside is null) return false;
            _model = LoadOn(_chip, weights, outside.Value);
        }
        else if (_cudaDevice == IntPtr.Zero) _model = _loadModel(weights, parameters);
        else
        {
            // Without flash attention, the calculation takes as much again as the context.
            var layout = RelaisWeightsLayout.Read(weights);
            if (ExpertsOutside(_cudaDevice, layout, 2 * ContextRoom + ((long)RelaisCudaRuntime.ReserveMiB << 20), layout.Experts.Count > 0) is not { } outside) return false;
            var evidence = new RelaisCudaRuntime.OffloadEvidence();
            LogCallback watchLoad = (_, text, _) =>
            {
                if (text == IntPtr.Zero || evidence.Confirmed) return;
                int length = 0;
                while (length < 200 && Marshal.ReadByte(text, length) != 0) length++;
                if (length < 200) evidence.Read(Marshal.PtrToStringUTF8(text, length) ?? "");
            };
            var log = Function<LogSet>("llama_log_set");
            try
            {
                log(watchLoad, IntPtr.Zero);
                _model = LoadOn(_cudaDevice, weights, outside);
            }
            finally { log(Silent, IntPtr.Zero); GC.KeepAlive(watchLoad); }
            if (!evidence.Confirmed) throw new InvalidOperationException("Le moteur résident n’a confirmé aucune couche sur CUDA0.");
        }
        if (_model == IntPtr.Zero) throw new InvalidOperationException("Le modèle local n’a pas pu être chargé.");
        _vocab = _vocabOf(_model);
        _vocabTokens = _vocabSize(_vocab);
        if (_vocabTokens <= 0) throw new InvalidDataException("Vocabulaire du modèle local invalide.");
        _logits = new float[_vocabTokens];
        _candidates = new TokenData[_vocabTokens];
        _pinned = GCHandle.Alloc(_candidates, GCHandleType.Pinned);
        _refusal = Sampling(out _legacyTopK);
        _suppressed(_vocab, out int suppressed);
        if (suppressed > 0) _refusal = "suppress";
        _probes = Enumerable.Range(32, 95).Select(code => (char)code).Append('\n').Concat("éàç’«…").Select(text => (Tokens: Tokens(Encoding.UTF8.GetBytes(text.ToString()), special: false), Text: text))
            .Where(probe => probe.Tokens.Length == 1).Select(probe => (probe.Tokens[0], probe.Text)).Append((_endToken(_vocab), '\0')).ToArray();
        return true;
    }

    private void ConfigureSampling(RelaisSamplingProfile? profile)
    {
        // Sampler state belongs to this request. Rebuild only this small chain; keep the loaded model and its prefix snapshots.
        if (_chain != IntPtr.Zero) _freeSampler(_chain);
        _chain = _chainInit(1);
        if (profile is null)
        {
            _chainAdd(_chain, _topK(_legacyTopK));
            _chainAdd(_chain, _greedy());
            return;
        }
        _chainAdd(_chain, _penalties(_vocabTokens, 64, (float)profile.RepeatPenalty, 0, (float)profile.PresencePenalty));
        _chainAdd(_chain, _topK(profile.TopK));
        _chainAdd(_chain, _topP((float)profile.TopP, 1));
        _chainAdd(_chain, _minP((float)profile.MinP, 1));
        _chainAdd(_chain, _temperature((float)profile.Temperature));
        _chainAdd(_chain, profile.Temperature == 0 ? _greedy() : _distribution(profile.Seed));
    }

    // common_init_sampler_from_model applies these GGUF keys over the defaults of llama-completion. A key that changes the
    // greedy token sends the model to the short process.
    private string? Sampling(out int topK)
    {
        topK = 40;
        string? Value(string key)
        {
            var buffer = new byte[512];
            int length = _meta(_model, "general.sampling." + key, buffer, (nuint)buffer.Length);
            return length < 0 ? null : Encoding.UTF8.GetString(buffer, 0, Math.Min(length, buffer.Length - 1));
        }
        static bool Number(string? text, double neutral) => text is null
            || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value == neutral;
        if (Value("sequence") is not null || !Number(Value("mirostat"), 0) || !Number(Value("xtc_probability"), 0) || !Number(Value("penalty_repeat"), 1))
            return "sampling";
        if (Value("top_k") is { } k)
        {
            if (!int.TryParse(k, NumberStyles.Integer, CultureInfo.InvariantCulture, out topK) || topK <= 0) return "sampling";
        }
        return null;
    }

    private void CreateContext((int Threads, int BatchThreads, int Batch, int MicroBatch) settings)
    {
        FreeContext();
        // common_context_params_to_llama for the arguments of RelaisLocalModel.EngineArguments. no_perf and swa_full are
        // the two defaults of llama-completion that differ from llama_context_default_params.
        var parameters = _contextDefaults();
        parameters.NCtx = 4096; parameters.NBatch = (uint)settings.Batch; parameters.NUbatch = (uint)settings.MicroBatch;
        parameters.NThreads = settings.Threads; parameters.NThreadsBatch = settings.BatchThreads;
        parameters.NoPerf = 0; parameters.SwaFull = 0;
        // On NVIDIA cards, CUDA stops the engine past some two thousand tokens read with flash attention (llama.cpp issue 33871).
        if (_cudaDevice != IntPtr.Zero) parameters.FlashAttnType = FlashAttentionOff;
        _context = _initContext(_model, parameters);
        if (_context == IntPtr.Zero) throw new InvalidOperationException("Le contexte du modèle local n’a pas pu être créé.");
        _setAbort(_context, _abortCheck, IntPtr.Zero);
        _settings = settings;
        _contextTokens = (int)_contextSize(_context);
        _batch = _batchInit(_context);
        if (_batch == IntPtr.Zero) throw new InvalidOperationException("Le contexte du modèle local n’a pas pu être créé.");
    }

    private byte[]? Prompt(RelaisLlamaRequest request)
    {
        // The application's own template (with --jinja) renders the turns, then the suffix of the reasoning mode.
        if (request.Suffix is not null) return Encoding.UTF8.GetBytes((request.ReasoningEffort is { } effort ? RelaisLocalModel.Qwen4Header(effort) : "")
            + (request.Gemma ? Gemma(request.System, request.Prompt) : ChatMl(request.System, request.Prompt)) + request.Suffix);
        // Without --jinja, llama-completion formats the GGUF template with llama_chat_apply_template (common/chat.cpp).
        var template = _template(_model, IntPtr.Zero);
        var source = template == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(template);
        if (string.IsNullOrEmpty(source) || source == "chatml") return null; // llama-completion would pick another template
        var texts = new List<IntPtr>();
        try
        {
            IntPtr Text(string value) { var pointer = Marshal.StringToCoTaskMemUTF8(value); texts.Add(pointer); return pointer; }
            var chat = new List<ChatMessage>();
            if (request.System.Length > 0) chat.Add(new() { Role = Text("system"), Content = Text(request.System) });
            chat.Add(new() { Role = Text("user"), Content = Text(request.Prompt) });
            int size = Encoding.UTF8.GetByteCount(request.System) + Encoding.UTF8.GetByteCount(request.Prompt) + 10;
            var buffer = new byte[size + size / 4];
            int length = _applyTemplate(template, chat.ToArray(), (nuint)chat.Count, true, buffer, buffer.Length);
            if (length < 0) return null;
            if (length > buffer.Length) { buffer = new byte[length]; length = _applyTemplate(template, chat.ToArray(), (nuint)chat.Count, true, buffer, buffer.Length); }
            return buffer[..length];
        }
        finally { foreach (var pointer in texts) Marshal.FreeCoTaskMem(pointer); }
    }

    internal static string ChatMl(string system, string user) =>
        (system.Length > 0 ? "<|im_start|>system\n" + system + "<|im_end|>\n" : "") + "<|im_start|>user\n" + user + "<|im_end|>\n<|im_start|>assistant\n";

    internal static string Gemma(string system, string user) =>
        (system.Length > 0 ? "<|turn>system\n" + system + "<turn|>\n" : "") + "<|turn>user\n" + user + "<turn|>\n<|turn>model\n";

    private int[] Tokens(byte[] text, bool special)
    {
        // common_tokenize: add_special as given, special tokens of the text parsed.
        var tokens = new int[text.Length + (special ? 2 : 0)];
        int count = _tokenize(_vocab, text, text.Length, tokens, tokens.Length, special, true);
        if (count == int.MinValue) throw new InvalidDataException("Demande trop longue pour le moteur local.");
        if (count < 0) { tokens = new int[-count]; count = _tokenize(_vocab, text, text.Length, tokens, tokens.Length, special, true); }
        return tokens[..Math.Max(count, 0)];
    }

    private byte[] PieceOf(int token, bool special)
    {
        var buffer = new byte[64];
        int length = _piece(_vocab, token, buffer, buffer.Length, 0, special);
        if (length < 0) { buffer = new byte[-length]; length = _piece(_vocab, token, buffer, buffer.Length, 0, special); }
        return buffer[..Math.Max(length, 0)];
    }

    private sealed record Completion(List<byte> Output, double FirstMs, int Tokens, double ReadMs, double WriteMs, int Thought, bool Cut, double? Preference, bool Full, bool Limited);

    // The main loop of llama-completion (tools/completion/completion.cpp) for --single-turn without display of the prompt:
    // prompt chunks of -b tokens, then one sampled token per step until -n, an end-of-generation token or the reverse prompt.
    // A reflection asked for comes before, in the same sequence: the prompt is read once, and the answer follows the closed block.
    private Completion Complete(int[] prompt, int start, RelaisLlamaRequest request, Stopwatch clock, Action<byte[]> written, Action<byte[]> reflected)
    {
        var output = new List<byte>(4096);
        double first = 0, began = clock.Elapsed.TotalMilliseconds, read = 0;
        int count = 0;
        var close = request.Thought > 0 ? Tokens(Encoding.UTF8.GetBytes(request.Close), special: false) : [];
        if (request.Thought > 0 && close.Length == 0) throw new InvalidDataException("La réflexion demandée n’a pas de fin.");
        // The answer keeps its room in the context, whatever the reflection would take.
        int thinking = close.Length == 0 ? 0 : Math.Max(0, Math.Min(request.Thought, _contextTokens - prompt.Length - request.Tokens - close.Length - 1)), thought = 0;
        bool reflecting = close.Length > 0, cut = false;
        double? preference = null;
        var history = new List<int>(prompt.Length + request.Tokens);
        history.AddRange(prompt.AsSpan(0, start)); // already in the working sequence
        // The reused prefix was not decoded in this request, but it belongs to its penalty history too.
        foreach (var token in prompt.AsSpan(0, start)) _accept(_chain, token);
        byte[]? stop = request.Stop is null ? null : Encoding.UTF8.GetBytes(request.Stop);
        int stopToken = stop is null ? -1 : Tokens(stop, special: false) is [var single] ? single : -1;
        var pending = new List<int>();
        int consumed = start, past = start, remaining = request.Tokens;
        bool reverse = false, full = false, grammarEnded = false;
        void Write(int token)
        {
            _accept(_chain, token);
            if (_grammar != IntPtr.Zero) _accept(_grammar, token);
            history.Add(token); pending.Add(token); remaining--;
            // Printed with LOG("%s"): a piece ends at its first NUL byte.
            var piece = PieceOf(token, special: false);
            int end = Array.IndexOf(piece, (byte)0);
            if (end >= 0) piece = piece[..end];
            output.AddRange(piece); count++;
            if (first == 0 && output.Count > 0) first = clock.Elapsed.TotalMilliseconds;
            if (request.Streamed) written(piece);
        }
        // What the grammar leaves no choice about is written without asking the model, and read with the token that follows it.
        void Forced()
        {
            if (!request.Plain || stop is not null || _grammar == IntPtr.Zero) return;
            var text = Imposed(out bool ended);
            // The last token stays with the model: it may write it together with what follows, as « [] » in one token. Cut after « [ », it is
            // led to fill the list.
            if (text.Length > 0)
                foreach (var token in Tokens(Encoding.UTF8.GetBytes(text), special: false).SkipLast(ended ? 0 : 1))
                {
                    if (remaining == 0) return;
                    Write(token);
                }
            grammarEnded = ended;
        }
        while (remaining != 0 && !reverse && !grammarEnded)
        {
            _cancel.ThrowIfCancellationRequested();
            if (pending.Count > 0)
            {
                if (!DecodePending(pending, past, request.Batch)) { full = true; break; }
                past += pending.Count;
            }
            pending.Clear();
            bool sampled = consumed >= prompt.Length;
            if (sampled && reflecting)
            {
                // The first token of the closing is the mark itself. What follows it is written by the application, not by the model.
                int token = thought < thinking ? Sample(free: true) : -1;
                if (read == 0) read = clock.Elapsed.TotalMilliseconds;
                cut = token < 0;
                reflecting = token >= 0 && token != close[0] && !_isEog(_vocab, token);
                foreach (var next in reflecting ? [token] : close) { history.Add(next); pending.Add(next); _accept(_chain, next); }
                if (reflecting)
                {
                    thought++;
                    if (request.Reflected) reflected(PieceOf(token, special: false));
                }
                else Forced();
                continue;
            }
            if (sampled)
            {
                int token = Sample();
                if (read == 0) read = clock.Elapsed.TotalMilliseconds;
                if (count == 0 && request.Choices is [var one, var other]
                    && Tokens(Encoding.UTF8.GetBytes(one), special: false) is [var a]
                    && Tokens(Encoding.UTF8.GetBytes(other), special: false) is [var b] && a != b && (token == a || token == b))
                    preference = Math.Round(_logits[a] - _logits[b], 3);
                Write(token);
                if (!_isEog(_vocab, token)) Forced();
            }
            else
            {
                while (consumed < prompt.Length)
                {
                    pending.Add(prompt[consumed]); history.Add(prompt[consumed]); _accept(_chain, prompt[consumed]); consumed++;
                    // llama-completion cuts its prompt every -b tokens from the first one: a resumed prompt keeps those cuts.
                    if (consumed % request.Batch == 0) break;
                }
                if (consumed >= prompt.Length && !reflecting) Forced();
            }
            if (consumed >= prompt.Length && stop is not null) reverse = Reverse(history, stop, stopToken);
            if (request.Plain)
            {
                // Only what the model writes ends its answer: the prompt of a conversation holds such tokens too.
                if (sampled && _isEog(_vocab, pending[^1])) break;
            }
            // As llama-completion, an end-of-generation token closes the output, even at the end of a prompt chunk.
            else if (pending.Count > 0 && _isEog(_vocab, pending[^1])) { output.AddRange(" [end of text]\n"u8.ToArray()); break; }
        }
        if (!request.Plain) output.AddRange("\n\n"u8.ToArray());
        double ended = clock.Elapsed.TotalMilliseconds;
        bool natural = count > 0 && _isEog(_vocab, history[^1]);
        bool limited = request.Plain && request.Tokens > 0 && remaining == 0 && !natural && !grammarEnded && !reverse;
        return new(output, first, count - (natural ? 1 : 0), (read == 0 ? ended : read) - began, read == 0 ? 0 : ended - read, thought, cut, preference, full, limited);
    }

    // One character at a time, the grammar itself tells what may follow: a single possible one is part of the text, two end it.
    private string Imposed(out bool ended)
    {
        ended = false;
        var text = new StringBuilder();
        var grammar = _cloneSampler(_grammar);
        var probes = _probes.Select(probe => new TokenData { Id = probe.Token }).ToArray();
        var handle = GCHandle.Alloc(probes, GCHandleType.Pinned);
        try
        {
            while (text.Length < 64)
            {
                for (int i = 0; i < probes.Length; i++) probes[i].Logit = 1f;
                var candidates = new TokenArray { Data = handle.AddrOfPinnedObject(), Size = (nuint)probes.Length, Selected = -1 };
                _apply(grammar, ref candidates);
                int only = Array.FindIndex(probes, probe => !float.IsNegativeInfinity(probe.Logit));
                if (only < 0 || Array.FindIndex(probes, only + 1, probe => !float.IsNegativeInfinity(probe.Logit)) >= 0) break;
                if (_probes[only].Text == '\0') { ended = true; break; }
                text.Append(_probes[only].Text);
                _accept(grammar, _probes[only].Token);
            }
        }
        finally { handle.Free(); _freeSampler(grammar); }
        return text.ToString();
    }

    // common_sampler_prev_str over the last 32 tokens, searched near its end, then the single-token form of the reverse prompt.
    private bool Reverse(List<int> history, byte[] stop, int stopToken)
    {
        var last = new List<byte>();
        foreach (var token in history.Skip(Math.Max(0, history.Count - 32))) last.AddRange(PieceOf(token, special: true));
        int from = last.Count > stop.Length + 2 ? last.Count - (stop.Length + 2) : 0;
        for (int i = from; i + stop.Length <= last.Count; i++)
            if (last.Skip(i).Take(stop.Length).SequenceEqual(stop)) return true;
        return last.Count > 0 && stopToken >= 0 && history[^1] == stopToken;
    }

    private void Fill(IntPtr batch, ReadOnlySpan<int> tokens, int start, bool everyOutput)
    {
        _clearBatch(batch);
        var position = new int[4]; // GGML_MROPE_SECTIONS, only the first one used for text, as common_batch fills it
        for (int i = 0; i < tokens.Length; i++)
        {
            int index = _addToken(batch, 0, tokens[i]);
            position[0] = start + i;
            // common_batch_get_one: logits for the last token of each batch only. A vector is pooled from every token.
            if (index != i || !_setPosition(batch, index, position) || (everyOutput || i == tokens.Length - 1) && !_setOutput(batch, index, true))
                throw new InvalidOperationException("Le lot du moteur local a été refusé.");
        }
    }

    internal bool DecodePending(List<int> pending, int past, int batch)
    {
        if (past + pending.Count >= _contextTokens) return false;
        // A forced prefix can follow a full prompt batch.
        var tokens = CollectionsMarshal.AsSpan(pending);
        for (int at = 0; at < tokens.Length; at += batch)
            Decode(tokens.Slice(at, Math.Min(batch, tokens.Length - at)), past + at);
        return true;
    }

    private void Decode(ReadOnlySpan<int> tokens, int start)
    {
        Fill(_batch, tokens, start, everyOutput: false);
        int status = _process(_context, DecodeProcess, _batch);
        if (status == 0) return;
        // 2 when the abort callback stopped the graph: llama.cpp has already removed the positions of this batch.
        _cancel.ThrowIfCancellationRequested();
        throw new InvalidOperationException($"Le moteur local a échoué pendant le calcul (code {status}).");
    }

    // common_sampler_sample without reasoning budget: the greedy token stays when the grammar accepts it, otherwise the
    // grammar filters every candidate and the chain chooses again.
    private int Sample(bool free = false)
    {
        var logits = _logitsOf(_context, -1);
        if (logits == IntPtr.Zero) throw new InvalidOperationException("Le moteur local n’a pas rendu de logits.");
        Marshal.Copy(logits, _logits, 0, _vocabTokens);
        int token = Choose(filter: false);
        if (free || _grammar == IntPtr.Zero) return token;
        var single = new[] { new TokenData { Id = token, Logit = 1f } };
        var handle = GCHandle.Alloc(single, GCHandleType.Pinned);
        try
        {
            var candidates = new TokenArray { Data = handle.AddrOfPinnedObject(), Size = 1, Selected = -1 };
            _apply(_grammar, ref candidates);
        }
        finally { handle.Free(); }
        return float.IsNegativeInfinity(single[0].Logit) ? Choose(filter: true) : token;
    }

    private int Choose(bool filter)
    {
        for (int i = 0; i < _vocabTokens; i++) _candidates[i] = new TokenData { Id = i, Logit = _logits[i] };
        var candidates = new TokenArray { Data = _pinned.AddrOfPinnedObject(), Size = (nuint)_vocabTokens, Selected = -1 };
        if (filter) _apply(_grammar, ref candidates);
        _apply(_chain, ref candidates);
        if (candidates.Selected < 0 || candidates.Selected >= (long)candidates.Size) throw new InvalidOperationException("Le moteur local n’a choisi aucun token.");
        return Marshal.ReadInt32(candidates.Data, checked((int)candidates.Selected * Marshal.SizeOf<TokenData>()));
    }

    /// <summary>llama-completion prints through the C runtime in text mode: on Windows every "\n" leaves as "\r\n".</summary>
    internal static byte[] Printed(List<byte> output)
    {
        var printed = new List<byte>(output.Count + 64);
        foreach (var value in output) { if (value == (byte)'\n') printed.Add((byte)'\r'); printed.Add(value); }
        return printed.ToArray();
    }

    // The vector of each text, in signed bytes scaled to its own largest component: the cosine of two vectors depends on neither
    // scale. Weights that cannot be used are refused, and the engine goes on.
    private RelaisLlamaReply Vectors(RelaisLlamaRequest request, string[] texts)
    {
        var clock = Stopwatch.StartNew();
        bool loaded = false, chip = false;
        if (!string.Equals(_vectorWeights, request.Weights, StringComparison.Ordinal))
        {
            UnloadVectors();
            _vectorModel = LoadSearch(request.Weights, out chip);
            if (_vectorModel == IntPtr.Zero) return new("declined", [], AllocationFailed: true);
            loaded = true;
        }
        if ((_vectorContext == IntPtr.Zero || _vectorThreads != request.Threads) && !CreateVectorContext(request.Threads)) { UnloadVectors(); return new("declined", [], AllocationFailed: true); }
        int size = _vectorSize(_vectorModel), read = 0;
        if (chip)
        {
            float[]? question = Vector(KnownQuestion, size, out _), answer = Vector(KnownAnswer, size, out _), other = Vector(KnownOther, size, out _);
            if (question is null || answer is null || other is null || !(Alike(question, answer) > Alike(question, other))) throw WrongChip();
        }
        _vectorWeights = request.Weights;
        double loading = loaded ? clock.Elapsed.TotalMilliseconds : 0;
        var output = new byte[checked(texts.Length * size)];
        for (int i = 0; i < texts.Length; i++)
        {
            _cancel.ThrowIfCancellationRequested();
            if (Vector(texts[i], size, out int count) is not { } values) { UnloadVectors(); return new("unsupported", []); }
            if (count <= 0) continue; // a vector of zeros, close to nothing
            RelaisVectors.Pack(values).CopyTo(output, i * size);
            read += count;
        }
        return new("ok", output, loaded, Math.Round(loading, 1), read, Math.Round(clock.Elapsed.TotalMilliseconds - loading, 1));
    }

    private static double Alike(float[] a, float[] b)
    {
        double both = 0, left = 0, right = 0;
        for (int i = 0; i < a.Length; i++) { both += a[i] * (double)b[i]; left += a[i] * (double)a[i]; right += b[i] * (double)b[i]; }
        return both / Math.Sqrt(left * right);
    }

    // Null when these weights give no vector; a text without a token counts none.
    private float[]? Vector(string source, int size, out int count)
    {
        // The text of a ticket names no special token here.
        var text = Encoding.UTF8.GetBytes(source);
        var tokens = new int[text.Length + 2];
        var values = new float[size];
        count = Math.Min(_tokenize(_vocabOf(_vectorModel), text, text.Length, tokens, tokens.Length, true, false), VectorTokens);
        if (count <= 0) return values;
        if (_memoryOf(_vectorContext) is var memory && memory != IntPtr.Zero) _clearMemory(memory, true);
        Fill(_vectorBatch, tokens.AsSpan(0, count), 0, everyOutput: true);
        int status = _process(_vectorContext, EncodeProcess, _vectorBatch);
        if (status != 0)
        {
            _cancel.ThrowIfCancellationRequested();
            throw new InvalidOperationException($"Le moteur local a échoué pendant le calcul (code {status}).");
        }
        var pointer = _vectorOf(_vectorContext, 0);
        if (pointer == IntPtr.Zero) return null;
        Marshal.Copy(pointer, values, 0, size);
        return values;
    }

    private bool CreateVectorContext(int threads)
    {
        FreeVectorContext();
        var parameters = _contextDefaults();
        // The weights declare how their vectors are pooled.
        parameters.NCtx = parameters.NBatch = parameters.NUbatch = VectorTokens;
        parameters.NThreads = parameters.NThreadsBatch = threads;
        parameters.Embeddings = 1;
        _vectorContext = _initContext(_vectorModel, parameters);
        if (_vectorContext == IntPtr.Zero) return false;
        _setAbort(_vectorContext, _abortCheck, IntPtr.Zero);
        _vectorThreads = threads;
        _vectorBatch = _batchInit(_vectorContext);
        return _vectorBatch != IntPtr.Zero;
    }

    private void FreeVectorContext()
    {
        if (_vectorBatch != IntPtr.Zero) { _freeBatch(_vectorBatch); _vectorBatch = IntPtr.Zero; }
        if (_vectorContext != IntPtr.Zero) { _freeContext(_vectorContext); _vectorContext = IntPtr.Zero; }
    }

    private void UnloadVectors()
    {
        FreeVectorContext();
        if (_vectorModel != IntPtr.Zero) { _freeModel(_vectorModel); _vectorModel = IntPtr.Zero; }
        _vectorWeights = null;
    }

    /// <summary>The score of one question against each passage, in the order of the passages. One pair is decoded at a time and
    /// the memory of the context is emptied between them: no score sees the passage before it. Weights that cannot rank are
    /// refused and the engine goes on.</summary>
    private RelaisLlamaReply Rank(RelaisLlamaRequest request, string question, string[] passages)
    {
        var clock = Stopwatch.StartNew();
        bool loaded = false, chip = false;
        if (!string.Equals(_rankWeights, request.Weights, StringComparison.Ordinal))
        {
            UnloadRank();
            _rankModel = LoadSearch(request.Weights, out chip);
            if (_rankModel == IntPtr.Zero) return new("declined", [], AllocationFailed: true);
            _rankVocab = _vocabOf(_rankModel);
            // Weights that declare another pooling compute vectors: forced into this slot they would give numbers that are not scores.
            if (DeclaresAnotherPooling(_rankModel)) { UnloadRank(); return new("unsupported", []); }
            // A score is one float per pair: with LLAMA_POOLING_TYPE_RANK, llama_get_embeddings_seq gives float[n_cls_out].
            uint? outputs = BindClassifier();
            if (outputs is null || outputs != 1u) { UnloadRank(); return new("unsupported", []); }
            // A weight that declares its own rerank template is rendered by the server; this slot reads the order built when
            // there is none (format_prompt_rerank, tools/server/server-common.cpp).
            var name = Marshal.StringToCoTaskMemUTF8("rerank");
            try { if (_template(_rankModel, name) != IntPtr.Zero) { UnloadRank(); return new("unsupported", []); } }
            finally { Marshal.FreeCoTaskMem(name); }
            var specials = BindRankSpecials();
            if (specials is null) { UnloadRank(); return new("unsupported", []); }
            _rankSpecials = specials.Value;
            loaded = true;
        }
        if ((_rankContext == IntPtr.Zero || _rankThreads != request.Threads) && !CreateRankContext(request.Threads)) { UnloadRank(); return new("declined", [], AllocationFailed: true); }
        if (chip && !(Score(KnownQuestion, KnownAnswer, out _) > Score(KnownQuestion, KnownOther, out _))) throw WrongChip();
        _rankWeights = request.Weights;
        double loading = loaded ? clock.Elapsed.TotalMilliseconds : 0;
        int read = 0;
        var scores = new float[passages.Length];
        for (int i = 0; i < passages.Length; i++)
        {
            _cancel.ThrowIfCancellationRequested();
            if (Score(question, passages[i], out int count) is not { } score) { UnloadRank(); return new("unsupported", []); }
            scores[i] = score;
            read += count;
        }
        var output = new byte[checked(scores.Length * ScoreBytes)];
        for (int i = 0; i < scores.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan(i * ScoreBytes, ScoreBytes), scores[i]);
        return new("ok", output, loaded, Math.Round(loading, 1), read, Math.Round(clock.Elapsed.TotalMilliseconds - loading, 1));
    }

    // Null when these weights give no score. An empty pair keeps the score of zero, close to nothing.
    private float? Score(string question, string passage, out int count)
    {
        var tokens = Pair(question, passage);
        count = tokens.Length;
        if (count == 0) return 0;
        if (_memoryOf(_rankContext) is var memory && memory != IntPtr.Zero) _clearMemory(memory, true);
        Fill(_rankBatch, tokens, 0, everyOutput: true);
        int status = _process(_rankContext, EncodeProcess, _rankBatch);
        if (status != 0)
        {
            _cancel.ThrowIfCancellationRequested();
            throw new InvalidOperationException($"Le moteur local a échoué pendant le calcul (code {status}).");
        }
        var pointer = _vectorOf(_rankContext, 0); // llama_get_embeddings_seq: the score of the sequence
        if (pointer == IntPtr.Zero) return null;
        var one = new float[1];
        Marshal.Copy(pointer, one, 0, 1);
        return one[0];
    }

    // One pair, in the order the server builds without a rerank template: the question and the passage tokenized without any
    // special token, then BOS, EOS and SEP added only where the weights ask for them.
    private int[] Pair(string question, string passage)
    {
        var query = Cut(_rankVocab, question, RankQuestionTokens);
        var doc = Cut(_rankVocab, passage, RankContextTokens - RankQuestionTokens - RankSpecialTokens);
        return RankTokens(query, doc, _rankSpecials.Bos, _rankSpecials.Eos, _rankSpecials.Sep, _rankSpecials.AddBos, _rankSpecials.AddEos, _rankSpecials.AddSep);
    }

    /// <summary>The order of format_prompt_rerank for weights that carry no rerank template: [BOS] question [EOS] [SEP] passage
    /// [EOS], each special token only where the weights ask for it. Question and passage hold no special token of their own.</summary>
    internal static int[] RankTokens(int[] question, int[] passage, int bos, int eos, int sep, bool addBos, bool addEos, bool addSep)
    {
        var tokens = new List<int>(question.Length + passage.Length + 3);
        if (addBos) tokens.Add(bos);
        tokens.AddRange(question);
        if (addEos) tokens.Add(eos);
        if (addSep) tokens.Add(sep);
        tokens.AddRange(passage);
        if (addEos) tokens.Add(eos);
        return [.. tokens];
    }

    // The tokens of one side of a pair, without any special token and cut so that the pair always fits the context.
    private int[] Cut(IntPtr vocab, string text, int limit)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var tokens = new int[bytes.Length + 1];
        int count = _tokenize(vocab, bytes, bytes.Length, tokens, tokens.Length, false, false);
        if (count == int.MinValue) throw new InvalidDataException("Demande trop longue pour le moteur local.");
        if (count < 0) { tokens = new int[-count]; count = _tokenize(vocab, bytes, bytes.Length, tokens, tokens.Length, false, false); }
        return tokens[..Math.Min(Math.Max(count, 0), limit)];
    }

    private bool CreateRankContext(int threads)
    {
        FreeRankContext();
        var parameters = _contextDefaults();
        parameters.NCtx = parameters.NBatch = parameters.NUbatch = RankContextTokens;
        parameters.NThreads = parameters.NThreadsBatch = threads;
        parameters.Embeddings = 1;
        // The weights are a classifier: the graph is pooled on its classification head, not on a vector.
        parameters.PoolingType = RankPoolingType;
        _rankContext = _initContext(_rankModel, parameters);
        if (_rankContext == IntPtr.Zero) return false;
        _setAbort(_rankContext, _abortCheck, IntPtr.Zero);
        _rankThreads = threads;
        _rankBatch = _batchInit(_rankContext);
        return _rankBatch != IntPtr.Zero;
    }

    private void FreeRankContext()
    {
        if (_rankBatch != IntPtr.Zero) { _freeBatch(_rankBatch); _rankBatch = IntPtr.Zero; }
        if (_rankContext != IntPtr.Zero) { _freeContext(_rankContext); _rankContext = IntPtr.Zero; }
    }

    private void UnloadRank()
    {
        FreeRankContext();
        if (_rankModel != IntPtr.Zero) { _freeModel(_rankModel); _rankModel = IntPtr.Zero; }
        _rankVocab = IntPtr.Zero;
        _rankWeights = null;
    }

    // The reranker exports are bound here, never in the constructor: a pack whose llama.dll predates them must not take the
    // whole resident engine down, only this ranking is refused then.
    private T? Optional<T>(string name) where T : Delegate
    {
        try { return Function<T>(name); }
        catch (EntryPointNotFoundException) { return null; }
    }

    // A reranker declares the rank pooling of its classification head in "<architecture>.pooling_type". Weights that say
    // nothing are left to the checks that follow; weights that name another pooling are not a reranker.
    private bool DeclaresAnotherPooling(IntPtr model)
    {
        string? Value(string key)
        {
            var buffer = new byte[128];
            int length = _meta(model, key, buffer, (nuint)buffer.Length);
            return length < 0 ? null : Encoding.UTF8.GetString(buffer, 0, Math.Min(length, buffer.Length - 1));
        }
        return Value("general.architecture") is { Length: > 0 } architecture && Value(architecture + ".pooling_type") is { } pooling
            && pooling != RankPoolingType.ToString(CultureInfo.InvariantCulture);
    }

    private uint? BindClassifier()
    {
        var outputs = Optional<Outputs>("llama_model_n_cls_out");
        return outputs is null ? null : outputs(_rankModel);
    }

    private RankSpecials? BindRankSpecials()
    {
        var bos = Optional<Special>("llama_vocab_bos");
        var eos = Optional<Special>("llama_vocab_eos");
        var sep = Optional<Special>("llama_vocab_sep");
        var addBos = Optional<AddSpecial>("llama_vocab_get_add_bos");
        var addEos = Optional<AddSpecial>("llama_vocab_get_add_eos");
        var addSep = Optional<AddSpecial>("llama_vocab_get_add_sep");
        if (bos is null || eos is null || sep is null || addBos is null || addEos is null || addSep is null) return null;
        // As the rerank prompt of the server: a weight with no end-of-sentence token takes the separator there. A negative id is
        // not a token of the vocabulary.
        int end = eos(_rankVocab);
        if (end < 0) end = sep(_rankVocab);
        return new(bos(_rankVocab), end, sep(_rankVocab), addBos(_rankVocab), addEos(_rankVocab), addSep(_rankVocab));
    }

    // Snapshots belong to one context and one model: they go with them.
    private void FreeContext()
    {
        _snapshots.Clear();
        if (_batch != IntPtr.Zero) { _freeBatch(_batch); _batch = IntPtr.Zero; }
        if (_context != IntPtr.Zero) { _freeContext(_context); _context = IntPtr.Zero; }
    }

    // Never two models: the previous one and its context are freed before the next one loads.
    private void Unload()
    {
        Clear();
        FreeContext();
        if (_chain != IntPtr.Zero) { _freeSampler(_chain); _chain = IntPtr.Zero; }
        if (_model != IntPtr.Zero) { _freeModel(_model); _model = IntPtr.Zero; }
        if (_pinned.IsAllocated) _pinned.Free();
        _logits = []; _candidates = []; _weights = null; _refusal = null; _vocab = IntPtr.Zero;
    }

    public void Dispose() { Unload(); UnloadVectors(); UnloadRank(); }
}

/// <summary>Snapshots of declared constant heads for one context, found by their exact tokens. Beyond the bounds in count and in
/// bytes, the least recently used goes first.</summary>
internal sealed class RelaisHeadCache(int maxCount, long maxBytes)
{
    internal sealed class Snapshot(int[] tokens, byte[] state)
    {
        public readonly int[] Tokens = tokens;
        public readonly byte[] State = state;
        // For the checks: the same head gives the same state whatever the question that followed it.
        public readonly long Hash = BitConverter.ToInt64(SHA256.HashData(state));
        public long Used;
    }
    private readonly List<Snapshot> _kept = [];
    private long _uses;
    internal int Count => _kept.Count;
    internal long Bytes => _kept.Sum(s => s.State.LongLength);

    internal Snapshot? Find(ReadOnlySpan<int> tokens)
    {
        foreach (var snapshot in _kept)
            if (snapshot.Tokens.AsSpan().SequenceEqual(tokens)) { snapshot.Used = ++_uses; return snapshot; }
        return null;
    }

    /// <summary>Null for a state larger than the bound: it is not kept.</summary>
    internal Snapshot? Add(int[] tokens, byte[] state)
    {
        if (state.LongLength > maxBytes) return null;
        long bytes = Bytes + state.LongLength;
        while (_kept.Count > 0 && (_kept.Count >= maxCount || bytes > maxBytes))
        {
            var oldest = _kept.MinBy(s => s.Used)!;
            _kept.Remove(oldest);
            bytes -= oldest.State.LongLength;
        }
        var added = new Snapshot(tokens, state) { Used = ++_uses };
        _kept.Add(added);
        return added;
    }

    internal void Clear() => _kept.Clear();
}
