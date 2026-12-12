namespace GlpiPilot.Core;

// Installed subset of the two official b13077 Windows x64 CUDA 13.5 archives.
internal static partial class RelaisCudaRuntime
{
    internal sealed record Entry(string Name, long Bytes, string Sha256);
    internal static readonly Entry[] EngineFiles =
    [
        new("LICENSE-LLVM-OpenMP", 19741, "fdad1758a9e1f9d5a81e18879b3406772115edc92c24bfa36b70c654f325e8e4"),
        new("ggml-base.dll", 856064, "3f3ba16b25db7bd7f59f745fd3e75c217b4df37538c2622941369ff3657cea1f"),
        new("ggml-cpu-alderlake.dll", 1511936, "e58b6d5c6baa766deb49d7951c927baf3d1d1e5816acaa855fc1cf753200b093"),
        new("ggml-cpu-cannonlake.dll", 1747456, "905eecf1eee43b90dea07277bc0a3cf3bbd0fc18595afe1cb6f3cec714492550"),
        new("ggml-cpu-cascadelake.dll", 1716736, "ba8bc3305d14e55124710b97629081eff389afb009f0a10b1c31d0d120c36746"),
        new("ggml-cpu-cooperlake.dll", 1725952, "c3ff5c72d427f5d4ad751a0579adca593ba01e20fd7df9858a49255359980f4d"),
        new("ggml-cpu-haswell.dll", 1518080, "17dd5f47e5e020742e9f379214771f344b5e3718ff22b2a4cb563df641de6ce3"),
        new("ggml-cpu-icelake.dll", 1724928, "128d832cb34afdc9b8e13e69ae41b42d73bf6a3cf4a1a5205ba4b97445a0ed9d"),
        new("ggml-cpu-ivybridge.dll", 1383936, "232bca79132db9aaa53bc16b7e6ca40f76385225330b75ec81e1cd40dfc31a5f"),
        new("ggml-cpu-piledriver.dll", 1378816, "a9b87b6d4b20ddfce48c3df66b9de120a19f3ac58ac186fd0b80a32b99d00fef"),
        new("ggml-cpu-sandybridge.dll", 1355264, "1fccf5ad24461677411275b10387f6273e0483b456ac9317e9ba90d80e856600"),
        new("ggml-cpu-sapphirerapids.dll", 2004480, "da21e408be3417bc0efd751817d3fd63c51c8739e402b356c1ae78ca9c1ddad4"),
        new("ggml-cpu-skylakex.dll", 1738752, "6a8573f617263e6be09c8acac9bccf87a259d245e79e10cadce8e0cd7b08836b"),
        new("ggml-cpu-sse42.dll", 977408, "02aeef1d5c60457df0e0579678c74f5955d5734a3f6a2506590a0a1e1586205c"),
        new("ggml-cpu-x64.dll", 970240, "529fc6a86670346377e4f9ca818ca7bc01a1cfb900a87cde7459f92ec932ed66"),
        new("ggml-cpu-zen4.dll", 1734656, "420849f4d71e31d0ee18e4f04f4942cdce6a82be46e3876cfe1c038dceb5ebcc"),
        new("ggml-cuda.dll", 226140160, "56d83a7ed91b34f5766eacda5c3e2e205dea2f3b34012b245d7035c931a179ce"),
        new("ggml.dll", 78848, "8ebf16017c648039cbe60ee0577f8655913203b396948049a1d86b792db249ff"),
        new("libomp.dll", 856064, "1e4222f195d84e7355109d778e751dfe3c085e42c947f7fe3d7853181329dd40"),
        new("llama-common.dll", 8871424, "634a48e88d6767eb77e22ae0c7cafe5f05e72edf734ad0ca3676bac76aecefbc"),
        new("llama-completion-impl.dll", 142848, "450dc6cb669e39a3a8b5a002d2620eba982f425a0259b2e3008985827166b264"),
        new("llama-completion.exe", 10240, "6f68f608f6028921a25154d6222d95591bda6e5c7042053f0c2064b6bf29800a"),
        new("llama-server-impl.dll", 10172928, "5ae005e9a773c98585302d403df6c28352af8339795356a095953f08c3c759bd"),
        new("llama-server.exe", 10240, "8d292a4798c71683e57d6c71ba9fe5e30a2a79e2a277452adf52ba754c77d622"),
        new("llama.dll", 4335616, "601c16e70bf14825e4694ca9b24e9ef2f2ad02e4253a56684b4b2cc3e2b4969d"),
        new("mtmd.dll", 3096064, "b7d70af58f05d87fc122f208957a5eee2c3b9eab852af9107547c7bf282dac74"),
    ];
    internal static readonly Entry[] LibraryFiles =
    [
        new("cublas64_13.dll", 55212656, "db5a1d5a0ed0ef126e005fc7449d3584353aaeb8739a18d716fe74be1254a3da"),
        new("cublasLt64_13.dll", 499102832, "ca478e1ea932f883ef4fc284f8f33d910079df4e77f9a2ec38d9b4387795f96f"),
        new("cudart64_13.dll", 551024, "16ab35d8150b6105b7e49da264d360db4ece090157ad48d226c1dc7254136008"),
    ];
}
