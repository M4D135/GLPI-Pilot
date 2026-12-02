using System.IO;
using System.Runtime.InteropServices;

namespace GlpiPilot.Core;

/// <summary>OpenVINO's native C interface. No Python interpreter or network service is involved.</summary>
internal sealed class RelaisDecisionOpenVino : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Create(out IntPtr core);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DevicesFn(IntPtr core, out DevicesList devices);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FreeDevices(ref DevicesList devices);
    [StructLayout(LayoutKind.Sequential)] private struct DevicesList { public IntPtr Values; public nuint Count; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FromFile(IntPtr core, [MarshalAs(UnmanagedType.LPUTF8Str)] string xml, [MarshalAs(UnmanagedType.LPUTF8Str)] string device, nuint count, out IntPtr compiled);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FromWideFile(IntPtr core, [MarshalAs(UnmanagedType.LPWStr)] string xml, [MarshalAs(UnmanagedType.LPUTF8Str)] string device, nuint count, out IntPtr compiled);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Get(IntPtr handle, out IntPtr result);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Size(IntPtr handle, out nuint bytes);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Run(IntPtr request);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Free(IntPtr value);

    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);

    private IntPtr _module, _core, _compiled, _request;
    private string? _device;
    public string[] Devices { get; private set; } = [];

    public RelaisDecisionOpenVino(string file, bool enumerateDevices = true)
    {
        file = Path.GetFullPath(file);
        if (!File.Exists(file)) throw new FileNotFoundException("Bibliothèque OpenVINO absente.");
        // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS resolves the packaged DLL's siblings.
        _module = OperatingSystem.IsWindows() ? LoadLibraryEx(file, IntPtr.Zero, 0x1100) : NativeLibrary.Load(file);
        if (_module == IntPtr.Zero) throw new DllNotFoundException("Le runtime OpenVINO local ne peut pas être chargé.");
        try
        {
            Check(Function<Create>("ov_core_create")(out _core));
            if (!enumerateDevices) return;
            Check(Function<DevicesFn>("ov_core_get_available_devices")(_core, out var list));
            try
            {
                if (list.Count > 128) throw new InvalidDataException("Inventaire de périphériques OpenVINO invalide.");
                Devices = Enumerable.Range(0, (int)list.Count).Select(i => Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(list.Values, i * IntPtr.Size)) ?? "").ToArray();
            }
            finally { Function<FreeDevices>("ov_available_devices_free")(ref list); }
        }
        catch { Dispose(); throw; }
    }

    private T Function<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_module, name));
    private static void Check(int status) { if (status != 0) throw new InvalidOperationException($"Le moteur OpenVINO a retourné le code {status}."); }
    internal static bool IsRuntimeError(Exception e) => e is InvalidOperationException or IOException or UnauthorizedAccessException
        or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or InvalidDataException;

    internal float[] Infer(string folder, string device, float[] features)
    {
        if (features.Length != RelaisDecisionEngine.Width) throw new InvalidDataException("Entrée de décision invalide.");
        if (_device != device || _request == IntPtr.Zero)
        {
            ResetModel();
            var xml = Path.GetFullPath(Path.Combine(folder, "intent.xml"));
            if (OperatingSystem.IsWindows() && NativeLibrary.TryGetExport(_module, "ov_core_compile_model_from_file_unicode", out var wide))
                Check(Marshal.GetDelegateForFunctionPointer<FromWideFile>(wide)(_core, xml, device, 0, out _compiled));
            else Check(Function<FromFile>("ov_core_compile_model_from_file")(_core, xml, device, 0, out _compiled));
            Check(Function<Get>("ov_compiled_model_create_infer_request")(_compiled, out _request)); _device = device;
        }
        Check(Function<Get>("ov_infer_request_get_input_tensor")(_request, out var input));
        try { Marshal.Copy(features, 0, Data(input, features.Length), features.Length); }
        finally { Release(ref input, "ov_tensor_free"); }
        Check(Function<Run>("ov_infer_request_infer")(_request));
        Check(Function<Get>("ov_infer_request_get_output_tensor")(_request, out var output));
        var scores = new float[RelaisDecisionEngine.Labels.Length];
        try { Marshal.Copy(Data(output, scores.Length), scores, 0, scores.Length); }
        finally { Release(ref output, "ov_tensor_free"); }
        if (scores.Any(s => !float.IsFinite(s))) throw new InvalidDataException("Scores OpenVINO invalides.");
        return scores;
    }

    private IntPtr Data(IntPtr tensor, int count)
    {
        Check(Function<Size>("ov_tensor_get_byte_size")(tensor, out var size));
        if (size != (nuint)(sizeof(float) * count)) throw new InvalidDataException("La taille du tenseur OpenVINO ne correspond pas au routeur.");
        Check(Function<Get>("ov_tensor_data")(tensor, out var data));
        if (data == IntPtr.Zero) throw new InvalidDataException("Tenseur OpenVINO vide.");
        return data;
    }

    private void Release(ref IntPtr handle, string symbol)
    {
        if (handle == IntPtr.Zero) return;
        Function<Free>(symbol)(handle); handle = IntPtr.Zero;
    }
    internal void ResetModel() { Release(ref _request, "ov_infer_request_free"); Release(ref _compiled, "ov_compiled_model_free"); _device = null; }
    public void Dispose()
    {
        if (_module == IntPtr.Zero) return;
        ResetModel(); Release(ref _core, "ov_core_free"); NativeLibrary.Free(_module); _module = IntPtr.Zero;
    }
}
