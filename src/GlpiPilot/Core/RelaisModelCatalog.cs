using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace GlpiPilot.Core;

// Fit is "ok", "tight", "too-large" or "unknown" for the memory of this workstation. Generation names the model family of the
// weights. MemoryEstimated: that need was not measured yet. Trial: proposed for comparison, never advised.
internal sealed record RelaisModelOption(string Id, string Name, long DownloadBytes, bool Installed, bool EngineInstalled,
    bool Recommended, string SourceUrl, string QuantizationUrl, string Description, long MemoryBytes = 0, string Fit = "unknown", string FitNote = "",
    bool MemoryShort = false, string Generation = "", bool Slow = false, bool MemoryEstimated = false, string Issue = "", bool Removable = false, int FileCount = 1,
    bool CanAdopt = false, bool Trial = false);

/// <summary>How a request is written for the weights. Gguf: the template of the weights, which has no reasoning mode. Thinking:
/// ChatML with Qwen's suffixes, and a private draft before a balanced or deep answer. Direct: ChatML with the empty think block
/// before every answer, for a reasoning model whose thinking stays off. Granite: ChatML whose empty block holds no line. Gemma: the turns
/// of Gemma 4, answered at once; GemmaLarge: the same with the empty thought channel its larger weights expect.</summary>
internal enum RelaisPromptStyle { Gguf, Thinking, Direct, Qwen4, Granite, Gemma, GemmaLarge }

internal sealed record RelaisModelFile(string Id, string Name, string Source, string Repository, string Revision, string RemoteFile,
    string FileName, long Bytes, string Sha256, string Description, string Generation, RelaisPromptStyle Style, bool Slow = false,
    bool Quotes = false)
{
    /// <summary>Measured as a reader of tickets: whether a ticket found is the problem asked about. The search decides without the others.</summary>
    internal bool Reads { get; init; }
    /// <summary>Elsewhere than on the models hub: a file of a release.</summary>
    internal string? Release { get; init; }
    /// <summary>Companion GGUFs form one model. MetadataOnly distinguishes metadata-only exports from tensor-bearing first files.</summary>
    internal IReadOnlyList<RelaisModelFile> AdditionalFiles { get; init; } = [];
    internal bool MetadataOnly { get; init; }
    internal IReadOnlyList<RelaisModelFile> Files => [this, .. AdditionalFiles];
    internal long DownloadBytes => checked(Bytes + AdditionalFiles.Sum(part => part.Bytes));
    internal string DownloadUrl => Release ?? $"https://huggingface.co/{Repository}/resolve/{Revision}/{RemoteFile}";
    // A slow model takes minutes per answer on a laptop processor: only its generations get the longer limit.
    internal TimeSpan GenerationLimit => TimeSpan.FromMinutes(Slow ? 12 : 4);
}

// Only application-owned entries can become executable inputs or download locations.
internal static partial class RelaisModelCatalog
{
    internal const string DefaultId = "qwen3-4b-instruct-2507";
    internal const string FastId = "qwen3.5-2b";
    internal const string PortableId = "qwen3.5-4b";
    internal const string BalancedId = "qwen3.5-9b";
    internal const string DistilledId = "qwen3.8-4b-distill";
    internal const string MediumId = "qwen3.8-9b-distill";
    internal const string ExpertId = "qwen3.8-27b";
    internal const string BonsaiId = "bonsai-2.5-27b";
    internal const string Granite8Id = "granite-4.2-8b", GraniteMicroId = "granite-4.0-micro";
    internal const string MeaningId = "bge-m3";
    internal const string RankingId = "bge-reranker-v2-m3";
    internal const string Qwen4Iq2Id = "qwen4-35b-a3b-iq2-xxs";
    internal const string Qwen4Iq3Id = "qwen4-35b-a3b-iq3-xxs";
    internal const string Qwen4Id = "qwen4-35b-a3b";
    internal const string Qwen4Iq3SId = "qwen4-35b-a3b-iq3-s", Qwen4Iq2SId = "qwen4-35b-a3b-iq2-s", Qwen4UdIq2MId = "qwen4-35b-a3b-ud-iq2-m";
    internal const string Gemma26Id = "gemma-4-26b-a4b", Gemma12Id = "gemma-4-12b", Gemma4Id = "gemma-4-e4b";
    /// <summary>Offered on trial, never by default: no workstation is advised one, and none is taken in place of the model chosen.</summary>
    internal static readonly string[] TrialIds = [Qwen4Iq3SId, Qwen4Iq2SId, Qwen4UdIq2MId, Gemma26Id, Gemma12Id, Gemma4Id, Granite8Id, GraniteMicroId];
    internal static readonly string[] ChatIds = [DistilledId, MediumId, Qwen4Iq2Id, Qwen4Iq3Id, Qwen4Id, .. TrialIds];
    internal static bool IsCurrent(string modelId) => ChatIds.Contains(modelId, StringComparer.Ordinal);
    internal static string SelectionNotice(string modelId) => IsCurrent(modelId) ? "" :
        "Votre ancien modèle est conservé et reste utilisable. Choisissez un modèle du catalogue pour le remplacer.";
    // Current chat models in the order shown by ChatIds. Older entries remain readable/installable for compatibility; no user weights are deleted.
    // Qwen4 GSQ-RCO keeps its n-gram table beside the tensor-bearing model; its Windows working set remains an estimate.
    private static readonly RelaisModelFile[] Models =
    [
        new(Qwen4Iq2Id, "Qwen4-35B-A3B · IQ2_XXS", "Qwen/Qwen4-35B-A3B", "OpenferenceLabs/Qwen4-35B-A3B-GGUF", "e197df45894e3c6a0f6bdb76647ea2afbbec8f44",
            "Qwen4-35B-A3B-IQ2_XXS.gguf", "qwen4-35b-a3b-iq2_xxs.gguf", 21205237280,
            "9871adc6c7e4ba73565687a7d2b5f1ee14315de34ba6884370459821c5a20c6b",
            "La plus petite version de Qwen4. La compression peut réduire la précision des réponses. Un seul fichier sur SSD, table n-gram incluse. Qualité et mémoire à confirmer sur Windows.",
            "Qwen 4", RelaisPromptStyle.Qwen4, Slow: true) { Reads = true },
        new(Qwen4Iq3Id, "Qwen4-35B-A3B · IQ3_XXS", "Qwen/Qwen4-35B-A3B", "OpenferenceLabs/Qwen4-35B-A3B-GGUF", "e197df45894e3c6a0f6bdb76647ea2afbbec8f44",
            "Qwen4-35B-A3B-IQ3_XXS.gguf", "qwen4-35b-a3b-iq3_xxs.gguf", 25363502368,
            "5cb53ffd955a3abcc7184ce0c0572aee7cd809678f20e67f34c143075c58f92d",
            "Version intermédiaire de Qwen4, moins compressée que la variante IQ2_XXS. Un seul fichier sur SSD, table n-gram incluse. Qualité et mémoire à confirmer sur Windows.",
            "Qwen 4", RelaisPromptStyle.Qwen4, Slow: true) { Reads = true },
        new(Qwen4Id, "Qwen4-35B-A3B · GSQ-RCO IQ3_XXS", "Qwen/Qwen4-35B-A3B", "ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF", "5ad37d0645bfce69cab202c1077fad1243e25bed",
            "Qwen4-35B-A3B-GSQ-RCO-IQ3_XXS-00001-of-00002.gguf", "qwen4-35b-a3b-gsq-rco-iq3_xxs-00001-of-00002.gguf", 15537914144,
            "6c9edd5ee7913f23bb57160408b0f9c7acf9d92354b84dcaba7bdbc0a0e5b033",
            "Gros modèle pour les postes de 32 Go, avec réglage de l’effort de réflexion et mémoire estimée à 16,5 Gio. Ses deux fichiers restent ensemble ; la table n-gram est lue sur le SSD, et les performances Windows restent à mesurer.",
            "Qwen 4", RelaisPromptStyle.Qwen4, Slow: true)
        {
            MetadataOnly = false, Reads = true,
            AdditionalFiles =
            [
                new(Qwen4Id, "Qwen4 · table n-gram", "Qwen/Qwen4-35B-A3B", "ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF", "5ad37d0645bfce69cab202c1077fad1243e25bed",
                    "ngram/Qwen4-35B-A3B-ngram-Q8_0.gguf", "qwen4-35b-a3b-gsq-rco-iq3_xxs-00002-of-00002.gguf", 21760487616,
                    "537fac733dd303202d4d13e517fd27eb0726b4e6452a45ae6540fa5db067ba0e", "", "Qwen 4", RelaisPromptStyle.Qwen4)
            ]
        },
        // On trial: chosen by hand only. Sizes and digests were read from the repositories on 22/12/2026; none was measured on a workstation of ours.
        new(Qwen4Iq3SId, "Qwen4-35B-A3B · GSQ-RCO IQ3_S", "Qwen/Qwen4-35B-A3B", "ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF", "5b8788d17dd22efd7ba0b78c05ac2d02ce35a121",
            "Qwen4-35B-A3B-GSQ-RCO-IQ3_S-00001-of-00002.gguf", "qwen4-35b-a3b-gsq-rco-iq3_s-00001-of-00002.gguf", 16613949728,
            "4177fa7433d4f4d98a079d2520ae85316151ed883b2a2f2fd1ab05d18c2d73c6",
            "Qwen4 un peu moins compressé que celui de 32 Go. D’après les essais publiés, il suit bien moins souvent un ordre glissé dans un texte. Ses deux fichiers restent ensemble.",
            "Qwen 4", RelaisPromptStyle.Qwen4, Slow: true)
        {
            Reads = true,
            AdditionalFiles =
            [
                new(Qwen4Iq3SId, "Qwen4 · table n-gram", "Qwen/Qwen4-35B-A3B", "ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF", "5b8788d17dd22efd7ba0b78c05ac2d02ce35a121",
                    "ngram/Qwen4-35B-A3B-ngram-Q8_0.gguf", "qwen4-35b-a3b-gsq-rco-iq3_s-00002-of-00002.gguf", 21760487616,
                    "537fac733dd303202d4d13e517fd27eb0726b4e6452a45ae6540fa5db067ba0e", "", "Qwen 4", RelaisPromptStyle.Qwen4)
            ]
        },
        new(Qwen4Iq2SId, "Qwen4-35B-A3B · GSQ-RCO IQ2_S", "Qwen/Qwen4-35B-A3B", "ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF", "5b8788d17dd22efd7ba0b78c05ac2d02ce35a121",
            "Qwen4-35B-A3B-GSQ-RCO-IQ2_S-00001-of-00002.gguf", "qwen4-35b-a3b-gsq-rco-iq2_s-00001-of-00002.gguf", 13386391840,
            "d7d93422aa6c6dc9b98aec2e641f4d623c01345e51a7252056694c794e09af11",
            "Le plus léger des Qwen4 du même auteur, pour un poste de 32 Go chargé ou une carte graphique de 16 Go. Plus compressé, il peut perdre en précision. Ses deux fichiers restent ensemble.",
            "Qwen 4", RelaisPromptStyle.Qwen4, Slow: true)
        {
            Reads = true,
            AdditionalFiles =
            [
                new(Qwen4Iq2SId, "Qwen4 · table n-gram", "Qwen/Qwen4-35B-A3B", "ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF", "5b8788d17dd22efd7ba0b78c05ac2d02ce35a121",
                    "ngram/Qwen4-35B-A3B-ngram-Q8_0.gguf", "qwen4-35b-a3b-gsq-rco-iq2_s-00002-of-00002.gguf", 21760487616,
                    "537fac733dd303202d4d13e517fd27eb0726b4e6452a45ae6540fa5db067ba0e", "", "Qwen 4", RelaisPromptStyle.Qwen4)
            ]
        },
        new(Qwen4UdIq2MId, "Qwen4-35B-A3B · UD-IQ2_M", "Qwen/Qwen4-35B-A3B", "unsloth/Qwen4-35B-A3B-GGUF", "3260a77d6f04ad2a5b227b1915b6a1d148140fad",
            "UD-IQ2_M/Qwen4-35B-A3B-UD-IQ2_M-00001-of-00002.gguf", "qwen4-35b-a3b-ud-iq2_m-00001-of-00002.gguf", 15092736096,
            "8d1e8959bfc6d8311ddb67caf71b3334fccff0d74550abccf89b92babd1327cd",
            "Qwen4 compressé par Unsloth, avec une table deux fois plus légère sur le SSD. Ses deux fichiers restent ensemble.",
            "Qwen 4", RelaisPromptStyle.Qwen4, Slow: true)
        {
            Reads = true,
            AdditionalFiles =
            [
                new(Qwen4UdIq2MId, "Qwen4 · table n-gram", "Qwen/Qwen4-35B-A3B", "unsloth/Qwen4-35B-A3B-GGUF", "3260a77d6f04ad2a5b227b1915b6a1d148140fad",
                    "UD-IQ2_M/Qwen4-35B-A3B-UD-IQ2_M-00002-of-00002.gguf", "qwen4-35b-a3b-ud-iq2_m-00002-of-00002.gguf", 11520258240,
                    "419b93856e79a6f2338160d98d3b6b75042c57786af92c3010405b7b808dc4b4", "", "Qwen 4", RelaisPromptStyle.Qwen4)
            ]
        },
        new(Gemma26Id, "Gemma 4 26B A4B QAT · Q4_0", "google/gemma-4-26B-A4B-it", "google/gemma-4-26B-A4B-it-qat-q4_0-gguf", "d1c082be9cf3c8a514acf63b8761f4b41935842e",
            "gemma-4-26B_q4_0-it.gguf", "gemma-4-26b-a4b-qat-q4_0.gguf", 14439363584, "3eca3b8f6d7baf218a7dd6bba5fb59a56ee25fe2d567b6f5f589b4f697eca51d",
            "Modèle de Google pour un poste de 32 Go : le meilleur français des essais publiés, faits sur sa version non compressée. Des textes abîmés sont signalés sur une puce graphique AMD.",
            "Gemma 4", RelaisPromptStyle.GemmaLarge, Slow: true) { Reads = true },
        new(Gemma12Id, "Gemma 4 12B QAT · Q4_0", "google/gemma-4-12B-it", "google/gemma-4-12B-it-qat-q4_0-gguf", "29d097773436b69ff9feafd636ab4cf873786537",
            "gemma-4-12b-it-qat-q4_0.gguf", "gemma-4-12b-qat-q4_0.gguf", 6975879296, "93567e57a8fe10b23569b9d9ec38cd005deedf71e29477c421a4b83f418a538b",
            "Modèle de Google pour un poste de 16 Go, à comparer au Qwen3.8-9B distillé. Il écrit lentement sur un processeur.",
            "Gemma 4", RelaisPromptStyle.GemmaLarge, Slow: true) { Reads = true },
        new(Gemma4Id, "Gemma 4 E4B QAT · Q4_0", "google/gemma-4-E4B-it", "google/gemma-4-E4B-it-qat-q4_0-gguf", "4b4a2c1d584be7264f87aac328a1bc739ce81b6c",
            "gemma-4-E4B_q4_0-it.gguf", "gemma-4-e4b-qat-q4_0.gguf", 5154941280, "676c35070db6dbe52f93e9c864ee0fba4eddea94b9c875d9cb10daff453fbaee",
            "Petit modèle de Google pour un poste de 16 Go sans carte graphique, à comparer au Qwen3.8-4B distillé.",
            "Gemma 4", RelaisPromptStyle.Gemma),
        // These are comparison candidates only, with their own templates. Never auto-install or auto-select them.
        new(Granite8Id, "Granite 4.2 8B · Q4_K_M", "ibm-granite/granite-4.2-8b", "ibm-granite/granite-4.2-8b-GGUF", "40810e10af3567962da08f06a982d795f4238bd5",
            "granite-4.2-8b-Q4_K_M.gguf", "granite-4.2-8b-q4_k_m.gguf", 5347917952, "16a9369d0805f80b7377d25d87f937a90c05dc04ad79173a52001e42c9aab311",
            "À comparer sur les demandes techniques en français. Vérifiez que chaque geste proposé est bien cité dans le ticket d’origine.",
            "Granite 4", RelaisPromptStyle.Granite, Slow: true) { Reads = true },
        new(GraniteMicroId, "Granite 4.0 Micro · Q4_K_M", "ibm-granite/granite-4.0-micro", "ibm-granite/granite-4.0-micro-GGUF", "a78efa9f873d675d25dc100e8d99ce14a78b7439",
            "granite-4.0-micro-Q4_K_M.gguf", "granite-4.0-micro-q4_k_m.gguf", 2099502528, "97c417dcc0534b0737c74016fb2af083cb17c3b51eaac621192d23961b7024eb",
            "Version légère pour les résumés et la rédaction. La recherche sélectionne les tickets. Relisez les détails et les références avant envoi.",
            "Granite 4", RelaisPromptStyle.Gguf),
        new(FastId, "Qwen3.5-2B · Q4_K_M", "Qwen/Qwen3.5-2B", "unsloth/Qwen3.5-2B-GGUF", "f6d5376be1edb4d416d56da11e5397a961aca8ae",
            "Qwen3.5-2B-Q4_K_M.gguf", "qwen3.5-2b-q4_k_m.gguf", 1280835840, "aaf42c8b7c3cab2bf3d69c355048d4a0ee9973d48f16c731c0520ee914699223",
            "Rapide, pour les petits postes. Il comprend la question et l’application cherche ; les étapes des tickets sont citées telles quelles, car il invente trop quand il rédige.", "Qwen 3.5", RelaisPromptStyle.Thinking, Quotes: true),
        new(DefaultId, "Qwen3-4B-Instruct-2507 · Q4_K_M", "Qwen/Qwen3-4B-Instruct-2507", "bartowski/Qwen_Qwen3-4B-Instruct-2507-GGUF", "ae44f08e1392f39c0e474af10c3ff8355c8b6688",
            "Qwen_Qwen3-4B-Instruct-2507-Q4_K_M.gguf", "qwen3-4b-instruct-2507-q4_k_m.gguf", 2497280736, "2fde00ce69dd4899c70d020845e2638353015bba0fdf161b3eb965f2bca4464e",
            "Portable. Réutilise les poids du pack Relais 4B déjà installé.", "Qwen 3", RelaisPromptStyle.Gguf),
        new(PortableId, "Qwen3.5-4B · Q4_K_M", "Qwen/Qwen3.5-4B", "unsloth/Qwen3.5-4B-GGUF", "e87f176479d0855a907a41277aca2f8ee7a09523",
            "Qwen3.5-4B-Q4_K_M.gguf", "qwen3.5-4b-q4_k_m.gguf", 2740937888, "00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4",
            "Portable. Suit mieux une conversation que Qwen3-4B, pour une taille proche.", "Qwen 3.5", RelaisPromptStyle.Thinking),
        // There is no small Qwen 3.8: a third party trained Qwen3.5-4B on texts of the largest one. Thinking stays off.
        new(DistilledId, "Qwen3.8-4B distillé · Q4_K_M", "empero-ai/Qwen3.8-4B-Distill", "empero-ai/Qwen3.8-4B-Distill-GGUF", "391fc7d103e3942a408def3e4f51c2f85d464417",
            "Qwen3.8-4B-Q4_K_M.gguf", "qwen3.8-4b-distill-q4_k_m.gguf", 2783446304, "dec96e8cf2e11b613bb46513dec485377f9ca5a351e71712ee0e244f287c6790",
            "Français plus fluide, mais il invente plus souvent un détail quand la question est précise. Qwen3.5-4B réentraîné par Empero sur des textes de Qwen 3.8.",
            "Distillé de Qwen 3.8", RelaisPromptStyle.Direct),
        new(MediumId, "Qwen3.8-9B distillé · Q4_K_M", "empero-ai/Qwen3.8-9B", "empero-ai/Qwen3.8-9B-Distill-GGUF", "760121cd70bb4c36b2b5ec58eb765e0df5987efe",
            "Qwen3.8-9B-Q4_K_M.gguf", "qwen3.8-9b-distill-q4_k_m.gguf", 5780090176, "df13d66021cef676f82be74053220fd75af6bf2a6a7fb77f5222ab9e50744a7a",
            "Modèle moyen pour les postes de 16 Go, distillé de Qwen3.8 dans l’architecture Qwen3.5-9B, avec réglage de la réflexion. Mémoire estimée à 8,2 Gio ; qualité et performances Windows restent à mesurer.",
            "Distillé de Qwen 3.8", RelaisPromptStyle.Thinking),
        new(BalancedId, "Qwen3.5-9B · Q4_K_M", "Qwen/Qwen3.5-9B", "unsloth/Qwen3.5-9B-GGUF", "3885219b6810b007914f3a7950a8d1b469d598a5",
            "Qwen3.5-9B-Q4_K_M.gguf", "qwen3.5-9b-q4_k_m.gguf", 5680522464, "03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8",
            "Équilibré. Plus de capacité pour les questions complexes, avec un coût de calcul supérieur au 4B.", "Qwen 3.5", RelaisPromptStyle.Thinking),
        // Qwen3.8-27B with ternary weights in a Hadamard basis (base model declared by PrismML, Apache 2.0). Q2_0 is the file for
        // stock llama.cpp from b11556, which applies the activation transform: the shipped b12921 does. Thinking stays off.
        new(BonsaiId, "Ternary-Bonsai-2.5-27B · Q2_0", "Qwen/Qwen3.8-27B", "prism-ml/Ternary-Bonsai-2.5-27B-GGUF", "28a7093cc25bc151cc2b284c5570f12ce343fdcf",
            "Ternary-Bonsai-2.5-27B-Q2_0.gguf", "ternary-bonsai-2.5-27b-q2_0.gguf", 7673194848, "84496171ca79d4d33fb45612a2afd8303ec494baf916281023b7dc9cb3b3b9fa",
            "À titre d’essai, trop lent pour converser : plusieurs minutes par réponse sur le processeur. Qwen3.8-27B en poids ternaires de PrismML, pour un poste de 16 Go.",
            "Qwen 3.8", RelaisPromptStyle.Direct, Slow: true),
        new(ExpertId, "Qwen3.8-27B · UD-IQ3_XXS", "Qwen/Qwen3.8-27B", "unsloth/Qwen3.8-27B-GGUF", "4af51b3542f775b0a8e4b310bfb3f17e01c306c9",
            "Qwen3.8-27B-UD-IQ3_XXS.gguf", "qwen3.8-27b-ud-iq3_xxs.gguf", 10934860704, "c0b7c3038681ed2e3040456c1dd45f9858b6c2290bed172c70388a94874f3eee",
            "Expert, pour un poste de 32 Go : le plus capable et le plus lent, plusieurs minutes par réponse sur le processeur.",
            "Qwen 3.8", RelaisPromptStyle.Thinking, Slow: true)
    ];
    /// <summary>The search by meaning: the vectors of the tickets and of the messages. Installed beside a language model, never
    /// selected as one.</summary>
    internal static readonly RelaisModelFile Meaning = new(MeaningId, "Recherche par le sens · bge-m3 Q4_K_M", "BAAI/bge-m3", "gpustack/bge-m3-GGUF",
        "2d48f1737679ad900d5c26c5aad5410e9c70fdca", "bge-m3-Q4_K_M.gguf", "bge-m3-q4_k_m.gguf", 437778496,
        "6d39681b26c61279ac1f82db35a04a05009e94c415b51c858ff571489a82fc06",
        "Retrouve les tickets qui parlent de la même chose avec d’autres mots, même mal écrits.", "", RelaisPromptStyle.Gguf);
    /// <summary>A separate cross-encoder for conversation recall. It never writes answers or joins the chat catalogue.</summary>
    internal static readonly RelaisModelFile Ranking = new(RankingId, "Reclassement des résultats · bge-reranker-v2-m3 Q8_0", "BAAI/bge-reranker-v2-m3", "gpustack/bge-reranker-v2-m3-GGUF",
        "3093af03b1a635e67b084b1d8c03c5f5e020fd05", "bge-reranker-v2-m3-Q8_0.gguf", "bge-reranker-v2-m3-q8_0.gguf", 635676416,
        "a43c7c9b11a4c1517e5bf95151960e1621d1b72f7a493364b01e386cf1aaa1d3",
        "Relit les souvenirs de conversation déjà trouvés pour les ordonner selon la question. Le gain de qualité n’est pas encore mesuré.", "", RelaisPromptStyle.Gguf);
    // Resolve the Windows network configuration again on each new installation.
    // In particular a failed startup on the company network must not pin its
    // proxy or a pooled connection after the user has left the VPN.
    private static HttpClient NewDownloadClient()
    {
        var handler = new HttpClientHandler { UseCookies = false, UseProxy = true, MaxAutomaticRedirections = 8 };
        if (OperatingSystem.IsWindows() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HTTPS_PROXY"))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ALL_PROXY"))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_PROXY")))
            handler.Proxy = WebRequest.GetSystemWebProxy();
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }
    // A proxy can hold a stalled connection open. Without new bytes for this long, the download stops and stays resumable.
    internal static TimeSpan DownloadIdleTimeout { get; set; } = TimeSpan.FromSeconds(90);
    private static string ManagedDirectory => Path.Combine(AppPaths.DataRoot, "Relais", "models");
    private static string ChoicePath => Path.Combine(AppPaths.DataRoot, "Relais", "selected-model.txt");
    internal static string PackDirectory => Path.Combine(AppContext.BaseDirectory, "wad", "relais");
    internal static string ExecutablePath(string root) => Path.GetFullPath(Path.Combine(root, "bin", OperatingSystem.IsWindows() ? "llama-completion.exe" : "llama-completion"));
    /// <summary>Anything the catalogue installs.</summary>
    internal static RelaisModelFile Get(string id) => id switch { MeaningId => Meaning, RankingId => Ranking, _ => Language(id) };
    /// <summary>A model that writes answers.</summary>
    internal static RelaisModelFile Language(string id) => Models.FirstOrDefault(model => model.Id == id)
        ?? throw new InvalidDataException("Modèle absent du catalogue Relais.");

    internal static RelaisModelFile? LanguageForWeights(string path) => Models.FirstOrDefault(model =>
        string.Equals(Path.GetFileName(path), model.FileName, StringComparison.OrdinalIgnoreCase));

    internal static string? WeightsPath(string root, RelaisModelFile model)
    {
        foreach (var path in WeightsCandidates(root, model))
        {
            if (model.Files.All(part => LooksLikeWeights(Path.Combine(Path.GetDirectoryName(path)!, part.FileName), part))) return Path.GetFullPath(path);
        }
        return null;
    }

    private const long Gibibyte = 1L << 30;
    // Peak working set of one generation process with the 4,096-token context of RelaisLocalModel.
    // Measured on the v5 benches for the 2B (1.9 GiB) and the 9B (8.2 GiB), and on the Windows runner of the CI for Bonsai
    // (7.4 GiB, resident engine). The others are estimates: each 4B is scaled from its weights with the same ratio; the Qwen 3.8
    // 27B counts its weights (10.2 GiB) plus the context and buffers. The distilled 9B borrows the measured need of its
    // Qwen3.5-9B architecture; Qwen4 counts 14.5 GiB of resident weights plus context and buffers, excluding the SSD n-gram table.
    // The Qwen4 files on trial count theirs the same way; the Gemma 4 ones count their weights, their context and their calculation.
    // The single-file variants carry an 11,520,258,048-byte n-gram table. Allow ~2 GiB beyond the remaining 9.02 / 12.89 GiB.
    private static readonly Dictionary<string, long> MemoryNeeds = new(StringComparer.Ordinal)
    {
        [FastId] = 19 * Gibibyte / 10, [DefaultId] = 37 * Gibibyte / 10, [PortableId] = 41 * Gibibyte / 10, [DistilledId] = 41 * Gibibyte / 10,
        [BalancedId] = 82 * Gibibyte / 10, [MediumId] = 82 * Gibibyte / 10, [Qwen4Id] = 165 * Gibibyte / 10,
        [Qwen4Iq2Id] = 111 * Gibibyte / 10, [Qwen4Iq3Id] = 15 * Gibibyte,
        [Qwen4Iq3SId] = 175 * Gibibyte / 10, [Qwen4Iq2SId] = 145 * Gibibyte / 10, [Qwen4UdIq2MId] = 161 * Gibibyte / 10,
        [Gemma26Id] = 152 * Gibibyte / 10, [Gemma12Id] = 82 * Gibibyte / 10, [Gemma4Id] = 58 * Gibibyte / 10,
        [Granite8Id] = 64 * Gibibyte / 10, [GraniteMicroId] = 4 * Gibibyte,
        [BonsaiId] = 74 * Gibibyte / 10, [ExpertId] = 117 * Gibibyte / 10
    };
    private static readonly HashSet<string> MeasuredNeeds = new([FastId, BalancedId, BonsaiId], StringComparer.Ordinal);

    internal static long MemoryNeed(string modelId) => MemoryNeeds[Language(modelId).Id];

    /// <summary>"ok" leaves most of the memory to Windows and the other applications. "tight" runs when
    /// they leave the memory free. "too-large" would push the workstation into its page file.</summary>
    internal static string Fit(long need, long total)
    {
        if (need <= 0 || total <= 0) return "unknown";
        if (need * 10 > total * 7) return "too-large";
        return need * 10 > total * 4 ? "tight" : "ok";
    }

    // Thresholds allow for the memory reserved by hardware on nominal 16 GB and 32 GB workstations.
    private static readonly string[] Advised = [Qwen4Id, Qwen4Iq3Id, Qwen4Iq2Id, MediumId, DistilledId];
    private const long LargeMemory = 30 * Gibibyte;
    private const long MediumMemory = 15 * Gibibyte;
    // Prefer current models by capacity without overriding a saved installed choice; retain the older fallback order.
    private static readonly string[] Preferred = [Qwen4Id, Qwen4Iq3Id, Qwen4Iq2Id, MediumId, DistilledId, BalancedId, FastId, PortableId, DefaultId, BonsaiId, ExpertId];

    /// <summary>The most capable model this workstation runs. A tight model is only advised while it fits
    /// in the free memory. An empty id means no model meets the known memory limits.</summary>
    internal static string RecommendedId((long Total, long Available) memory)
    {
        foreach (var id in Advised)
        {
            if ((id == Qwen4Id && memory.Total < LargeMemory) || (id == MediumId && memory.Total < MediumMemory)) continue;
            long need = MemoryNeeds[id];
            var fit = Fit(need, memory.Total);
            if (fit == "ok" || (fit == "tight" && memory.Available >= need + Gibibyte)) return id;
        }
        // Unknown hardware keeps a default suggestion; known shortages must not bypass the tight-model margin.
        return memory.Total <= 0 ? DistilledId : string.Empty;
    }

    /// <summary>A size in Gio, as a person reads it.</summary>
    internal static string Size(long bytes) => (bytes / (double)Gibibyte).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');

    internal static string FitNote(long need, (long Total, long Available) memory)
    {
        var fit = Fit(need, memory.Total);
        if (fit == "unknown") return "";
        if (fit == "too-large") return $"Trop lourd pour ce poste : {Size(need)} Gio nécessaires pour {Size(memory.Total)} Gio de RAM.";
        if (memory.Available < need + Gibibyte)
            return $"{Size(need)} Gio nécessaires, {Size(memory.Available)} Gio libres en ce moment. Fermez des applications avant de l’utiliser.";
        return fit == "tight" ? "Possible sur ce poste. Il occupe plus de 40 % de la mémoire : fermez les applications gourmandes pendant son utilisation."
            : "Adapté à la mémoire de ce poste.";
    }

    internal static IReadOnlyList<RelaisModelOption> List(string packRoot) => List(packRoot,
        RelaisLocalModel.LoadedWeights is { } weights && LanguageForWeights(weights) is { } model ? Without(RelaisDecisionHardware.Memory(), model.Id) : RelaisDecisionHardware.Memory());

    /// <summary>The memory as it would be without the model that is loaded: the one in service must not make itself look too heavy.</summary>
    internal static (long Total, long Available) Without((long Total, long Available) memory, string modelId) =>
        memory with { Available = Math.Min(memory.Total, memory.Available + MemoryNeed(modelId)) };

    internal static IReadOnlyList<RelaisModelOption> List(string packRoot, (long Total, long Available) memory)
    {
        bool engine = File.Exists(ExecutablePath(packRoot));
        var recommended = RecommendedId(memory);
        return ChatIds.Select(Language).Select(model =>
        {
            bool installed = WeightsPath(packRoot, model) is not null;
            bool canAdopt = !installed && AdoptionDirectory(packRoot, model) is not null;
            return new RelaisModelOption(model.Id, model.Name, model.DownloadBytes, installed,
                engine, model.Id == recommended, "https://huggingface.co/" + model.Source, $"https://huggingface.co/{model.Repository}/blob/{model.Revision}/{model.RemoteFile}", model.Description,
                MemoryNeeds[model.Id], Fit(MemoryNeeds[model.Id], memory.Total), FitNote(MemoryNeeds[model.Id], memory),
                // The free memory of the moment does not cover the model, whatever the installed memory allows.
                memory.Total > 0 && memory.Available < MemoryNeeds[model.Id] + Gibibyte, model.Generation, model.Slow,
                !MeasuredNeeds.Contains(model.Id), installed ? "" : WeightsIssue(packRoot, model, canAdopt),
                Removable: CanRemoveChat(packRoot, model), FileCount: model.Files.Count, CanAdopt: canAdopt, Trial: TrialIds.Contains(model.Id));
        }).ToArray();
    }

    // A display choice, never the active model. Keep the hardware recommendation, one alternative
    // per family and the complete list for manual use. Leave the 1 GiB margin even on high-RAM machines.
    internal static string[] Shortlist(IReadOnlyList<RelaisModelOption> models)
    {
        bool Fits(RelaisModelOption m) => !m.MemoryShort && m.Issue.Length == 0 &&
            (m.Fit is "ok" or "tight" || m.Fit == "unknown" && m.Recommended && !m.Trial);
        var available = models.Where(Fits).ToDictionary(m => m.Id, StringComparer.Ordinal);
        var chosen = new List<string>(3);
        void First(params string[] ids)
        {
            if (ids.FirstOrDefault(available.ContainsKey) is { } id) chosen.Add(id);
        }
        // Preserve the memory thresholds of RecommendedId. A transient shortage may still
        // rule out that model, in which case prefer a lighter installed-machine profile.
        if (models.SingleOrDefault(m => m.Recommended && !m.Trial) is { } advised)
            First(Advised.SkipWhile(id => id != advised.Id).ToArray());
        First(GraniteMicroId, Granite8Id);
        First(Gemma4Id, Gemma12Id);
        return chosen.ToArray();
    }

    /// <summary>The search by meaning, as the list shows the models.</summary>
    internal static RelaisModelOption MeaningOption(string packRoot) => new(Meaning.Id, Meaning.Name, Meaning.Bytes, WeightsPath(packRoot, Meaning) is not null,
        File.Exists(ExecutablePath(packRoot)), false, "https://huggingface.co/" + Meaning.Source,
        $"https://huggingface.co/{Meaning.Repository}/blob/{Meaning.Revision}/{Meaning.RemoteFile}", Meaning.Description,
        Issue: WeightsIssue(packRoot, Meaning));

    /// <summary>The optional ranking component, with the same inventory checks as semantic embeddings.</summary>
    internal static RelaisModelOption RankingOption(string packRoot) => new(Ranking.Id, Ranking.Name, Ranking.Bytes, WeightsPath(packRoot, Ranking) is not null,
        File.Exists(ExecutablePath(packRoot)), false, "https://huggingface.co/" + Ranking.Source,
        $"https://huggingface.co/{Ranking.Repository}/blob/{Ranking.Revision}/{Ranking.RemoteFile}", Ranking.Description,
        Issue: WeightsIssue(packRoot, Ranking), Removable: RankingTargets(packRoot).Any(File.Exists));

    internal static string SelectedId(string? packRoot = null)
    {
        var root = packRoot ?? PackDirectory;
        foreach (var choicePath in Portable(root) ? new[] { ChoicePath, Path.Combine(PortableDirectory, "selected-model.txt") } : new[] { ChoicePath })
        try
        {
            var choice = new FileInfo(choicePath);
            if (choice.Exists && choice.Length <= 128)
            {
                var id = File.ReadAllText(choice.FullName).Trim();
                if (Models.FirstOrDefault(model => model.Id == id) is { } selected && WeightsPath(root, selected) is not null) return id;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return Preferred.FirstOrDefault(id => WeightsPath(root, Language(id)) is not null) ?? DistilledId;
    }

    internal static void Select(string packRoot, string modelId)
    {
        var model = Language(modelId);
        if (WeightsPath(packRoot, model) is null) throw new InvalidOperationException("Installez d’abord les poids du modèle sélectionné.");
        var path = ChoicePath;
        UpdateService.EnsureNoLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, model.Id); File.Move(temporary, path, overwrite: true); }
        finally { File.Delete(temporary); }
    }

    // Read-only inventory requested by the operator. Installation rechecks the files under its own lease.
    internal static async Task<object> InstallationPlanAsync(string id, bool includeMeaning, CancellationToken ct)
    {
        if (!ChatIds.Contains(id) && id is not (MeaningId or RankingId)) throw new InvalidOperationException("Modèle inconnu.");
        var models = new List<RelaisModelFile> { Get(id) };
        if (includeMeaning && ChatIds.Contains(id)) models.Add(Meaning);
        var files = new List<object>();
        long required = 0;
        foreach (var model in models)
        {
            var directory = StorageDirectory(PackDirectory, model);
            var bundled = false;
            foreach (var folder in BundledWeightsDirectories(PackDirectory, model))
                if (!string.Equals(folder, directory, StringComparison.OrdinalIgnoreCase) && await CompleteDirectoryAsync(folder, model, ct))
                { bundled = true; break; }
            foreach (var part in model.Files)
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(directory, part.FileName);
                bool present = bundled || (File.Exists(path) && await MatchesAsync(path, part, ct))
                    || await VerifiedBrowserFileAsync(directory, part, ct) is not null;
                long remaining = present ? 0 : Math.Max(0L, part.Bytes - PartialBytes(path + ".partial", part.Bytes));
                required += remaining;
                files.Add(new { name = part.FileName, verified = present, remaining, size = part.Bytes });
            }
        }
        var available = new DriveInfo(Path.GetPathRoot(StorageDirectory(PackDirectory, Get(id)))!).AvailableFreeSpace;
        return new { files, available, required, enough = available >= required };
    }

    private static async Task<RemovalFile?> VerifiedBrowserFileAsync(string directory, RelaisModelFile part, CancellationToken ct)
    {
        if (BrowserAlias(directory, part) is not { } path) return null;
        var source = InspectRemovalFile(path);
        if (!await MatchesAsync(path, part, ct).ConfigureAwait(false)) return null;
        var target = Path.Combine(directory, part.FileName);
        if (File.Exists(target) || Directory.Exists(target))
            throw new InvalidDataException("Le fichier " + part.FileName + " empêche le renommage du GGUF vérifié. Conservez-le sous un autre nom puis réessayez.");
        return source;
    }

    internal static async Task InstallAsync(string packRoot, string modelId, CancellationToken ct, IProgress<long>? received = null,
        Func<Action?, Task>? activate = null)
    {
        using var http = NewDownloadClient();
        var model = Get(modelId);
        await InstallFileAsync(packRoot, model, StorageDirectory(packRoot, model, writing: true), http, ct, received, activate).ConfigureAwait(false);
    }

    // Only the final replacement and selection need the desktop engine. The file lease
    // remains held from initial verification until activation finishes. A null action
    // indicates an already verified installation that may still need to be selected.
    internal static async Task InstallFileAsync(string packRoot, RelaisModelFile model, string directory, HttpClient http, CancellationToken ct,
        IProgress<long>? received = null, Func<Action?, Task>? activate = null)
    {
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(ExecutablePath(packRoot))) throw new InvalidOperationException("Installez le moteur llama.cpp du pack Relais avant les poids.");
        var target = Path.Combine(directory, model.FileName);
        using var lease = LockDirectory(directory, target);
        var verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var aliases = new List<(RemovalFile Source, string Target)>();
        foreach (var part in model.Files)
        {
            var existing = Path.Combine(directory, part.FileName);
            if (File.Exists(existing) && await MatchesAsync(existing, part, ct).ConfigureAwait(false)) verified.Add(part.FileName);
            else if (await VerifiedBrowserFileAsync(directory, part, ct).ConfigureAwait(false) is { } source)
            {
                aliases.Add((source, existing));
                verified.Add(part.FileName);
            }
        }
        var installed = verified.Count == model.Files.Count && aliases.Count == 0;
        if (verified.Count != model.Files.Count)
            foreach (var bundled in BundledWeightsDirectories(packRoot, model).Where(folder => !string.Equals(folder, directory, StringComparison.OrdinalIgnoreCase)))
                if (await CompleteDirectoryAsync(bundled, model, ct).ConfigureAwait(false)) { installed = true; break; }
        if (installed)
        {
            received?.Report(model.DownloadBytes);
            ct.ThrowIfCancellationRequested();
            if (activate is not null) await activate(null).ConfigureAwait(false);
            return;
        }
        var remaining = model.Files.Where(part => !verified.Contains(part.FileName))
            .Sum(part => Math.Max(0, part.Bytes - PartialBytes(Path.Combine(directory, part.FileName) + ".partial", part.Bytes)));
        if (new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace < remaining)
            throw new IOException("Espace disque insuffisant pour les fichiers du modèle sélectionné.");
        var prepared = new List<(string Partial, string Target)>();
        long completed = 0;
        foreach (var part in model.Files)
        {
            var destination = Path.Combine(directory, part.FileName);
            // Verify every part of this directory; never assemble a model from different installations.
            if (verified.Contains(part.FileName))
            { completed += part.Bytes; received?.Report(completed); continue; }
            var offset = completed;
            var progress = new BytesProgress(value => received?.Report(offset + value));
            if (destination != target) await CopyCompanionAsync(destination, part, BundledWeightsDirectories(packRoot, model).Prepend(directory), progress, ct).ConfigureAwait(false);
            var partial = await PrepareFileAsync(destination, part, http, ct, progress).ConfigureAwait(false);
            prepared.Add((partial, destination));
            completed += part.Bytes;
        }
        ct.ThrowIfCancellationRequested();
        void ReplaceVerifiedFiles()
        {
            ct.ThrowIfCancellationRequested();
            // The entry file is published last. Do not cancel between the parts of a model.
            foreach (var (partial, destination) in prepared.AsEnumerable().Reverse())
                if (destination != target) PublishWeights(partial, destination);
            if (aliases.Count > 0) PublishLocalNames(aliases);
            foreach (var (partial, destination) in prepared)
                if (destination == target) PublishWeights(partial, destination);
        }
        if (activate is null) ReplaceVerifiedFiles();
        else await activate(ReplaceVerifiedFiles).ConfigureAwait(false);
    }

    private sealed class BytesProgress(Action<long> report) : IProgress<long> { public void Report(long value) => report(value); }

    private static long PartialBytes(string path, long maximum)
    {
        UpdateService.EnsureNoLinks(path);
        return File.Exists(path) && new FileInfo(path).Length <= maximum ? new FileInfo(path).Length : 0;
    }

    // The compressions of Qwen4 share one table, and each keeps its own copy: the one that is already here is copied, not received again.
    private static async Task CopyCompanionAsync(string target, RelaisModelFile part, IEnumerable<string> directories, IProgress<long> progress, CancellationToken ct)
    {
        var partial = target + ".partial";
        if (PartialBytes(partial, part.Bytes) > 0) return;
        foreach (var twin in directories.Where(Directory.Exists).SelectMany(folder => new DirectoryInfo(folder).GetFiles("*.gguf"))
            .Where(file => file.Length == part.Bytes && file.FullName != Path.GetFullPath(target)).ToList())
        {
            var same = false;
            try
            {
                UpdateService.EnsureNoLinks(twin.FullName);
                await using var source = twin.OpenRead();
                await using var copy = File.Create(partial);
                same = Convert.ToHexString(await HashAndCopyAsync(source, copy, 0, progress, ct).ConfigureAwait(false)).Equals(part.Sha256, StringComparison.OrdinalIgnoreCase);
            }
            // A twin that cannot be read changes nothing: the file is received as usual.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
            finally { if (!same) File.Delete(partial); }
            if (same) return;
        }
    }

    private static async Task<string> PrepareFileAsync(string target, RelaisModelFile model, HttpClient http, CancellationToken ct, IProgress<long>? received)
    {
        // A cancelled or interrupted request leaves each verified/resumable staging file in place.
        var partial = target + ".partial";
        UpdateService.EnsureNoLinks(partial);
        await using (var file = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 131072, useAsync: true))
        {
            if (file.Length > model.Bytes) file.SetLength(0);
            if (file.Length < model.Bytes) await DownloadAsync(file, model, http, ct, received).ConfigureAwait(false);
            else received?.Report(model.Bytes);
            await file.FlushAsync(ct).ConfigureAwait(false);
            file.Flush(flushToDisk: true);
        }
        if (!await MatchesAsync(partial, model, ct).ConfigureAwait(false))
        {
            File.Delete(partial);
            throw new InvalidDataException("La taille ou l’empreinte SHA-256 du téléchargement est incorrecte.");
        }
        return partial;
    }

    private static FileStream LockDirectory(string directory, string target)
    {
        UpdateService.EnsureNoLinks(target);
        Directory.CreateDirectory(directory);
        var lockPath = Path.Combine(directory, ".install.lock");
        UpdateService.EnsureNoLinks(lockPath);
        try { return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new IOException("Le dossier des modèles est occupé ou inaccessible.", error); }
    }

    private static async Task<bool> ExistingModelAsync(string packRoot, string target, RelaisModelFile model, CancellationToken ct)
    {
        // A bad file in an old application folder must not hide a valid user model or prevent its repair.
        foreach (var directory in new[] { Path.GetDirectoryName(target)! }.Concat(BundledWeightsDirectories(packRoot, model)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (await CompleteDirectoryAsync(directory, model, ct).ConfigureAwait(false)) return true;
        return false;
    }

    private static async Task<bool> CompleteDirectoryAsync(string directory, RelaisModelFile model, CancellationToken ct)
    {
        if (!model.Files.All(part => File.Exists(Path.Combine(directory, part.FileName)))) return false;
        foreach (var part in model.Files)
            if (!await MatchesAsync(Path.Combine(directory, part.FileName), part, ct).ConfigureAwait(false)) return false;
        return true;
    }

    private static async Task<bool> MatchesAsync(string path, RelaisModelFile model, CancellationToken ct,
        IProgress<long>? progress = null, long done = 0)
    {
        UpdateService.EnsureNoLinks(path);
        await using var file = File.OpenRead(path);
        var matches = false;
        if (file.Length == model.Bytes)
        {
            var hash = progress is null ? await SHA256.HashDataAsync(file, ct).ConfigureAwait(false)
                : await HashAndCopyAsync(file, Stream.Null, done, progress, ct).ConfigureAwait(false);
            matches = Convert.ToHexString(hash).Equals(model.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        RememberWeightsCheck(path, matches);
        return matches;
    }

    private static async Task DownloadAsync(FileStream file, RelaisModelFile model, HttpClient http, CancellationToken ct, IProgress<long>? received)
    {
        var drive = new DriveInfo(Path.GetPathRoot(file.Name)!);
        if (drive.AvailableFreeSpace < model.Bytes - file.Length) throw new IOException("Espace disque insuffisant pour les poids sélectionnés.");
        var segmented = model.Release is null && IsCurrent(model.Id);
        var failures = 0;
        var segments = 0;
        while (file.Length < model.Bytes)
        {
            ct.ThrowIfCancellationRequested();
            var offset = file.Length;
            if (++segments > 4096) throw new IOException("Trop de réponses fragmentées du dépôt. Utilisez l’import GGUF.");
            try
            {
                await ReceiveRangeAsync(file, model, http, offset, segmented, ct, received).ConfigureAwait(false);
                failures = 0;
            }
            catch (Exception error) when (segmented && !ct.IsCancellationRequested && failures < 3 &&
                (error is HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout or HttpStatusCode.InternalServerError }
                 || error is RelaisReceptionException))
            {
                if (file.Length == model.Bytes) break; // SHA-256 is still mandatory.
                await Task.Delay(TimeSpan.FromSeconds(1 << ++failures), ct).ConfigureAwait(false);
            }
        }
    }

    private sealed class RelaisReceptionException(string message) : IOException(message);

    private static async Task ReceiveRangeAsync(FileStream file, RelaisModelFile model, HttpClient http, long offset,
        bool segmented, CancellationToken ct, IProgress<long>? received)
    {
        // Start each range at the pinned repository, never at an expired CDN redirect.
        const long chunk = 256L * 1024 * 1024;
        var end = segmented ? Math.Min(model.Bytes, offset + chunk) - 1 : model.Bytes - 1;
        using var request = new HttpRequestMessage(HttpMethod.Get, model.DownloadUrl);
        request.Headers.UserAgent.ParseAdd("GLPI-Pilot/" + AppPaths.ApplicationVersion);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if (segmented || offset > 0) request.Headers.Range = new RangeHeaderValue(offset, segmented ? end : null);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            idle.CancelAfter(DownloadIdleTimeout);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (range?.From != offset || range.Unit != "bytes" || range.To is not long last || last < offset
                    || last > end || range.Length != model.Bytes || (!segmented && last != end))
                    throw new InvalidDataException("La plage du téléchargement ne correspond pas au modèle publié.");
                end = last;
            }
            else if (response.StatusCode == HttpStatusCode.OK)
            {
                if (response.Content.Headers.ContentLength is long size && size != model.Bytes)
                    throw new InvalidDataException("La taille reçue ne correspond pas au modèle. La reprise est conservée.");
                if (offset > 0 && segmented)
                    throw new InvalidDataException("Le serveur ignore la reprise. Le fichier partiel est conservé. Utilisez les liens du navigateur puis Importer les GGUF.");
                offset = 0;
                end = model.Bytes - 1;
                file.SetLength(0);
            }
            else throw new InvalidDataException("Réponse de téléchargement inattendue.");
            if (response.Content.Headers.ContentLength is long length && length != end - offset + 1)
                throw new InvalidDataException("La taille annoncée diffère de celle publiée pour ce modèle.");
            file.Position = offset;
            long lastReported = offset;
            received?.Report(offset);
            await using var source = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
            byte[] buffer = new byte[131072];
            while (true)
            {
                idle.CancelAfter(DownloadIdleTimeout);
                int read;
                try { read = await source.ReadAsync(buffer, idle.Token).ConfigureAwait(false); }
                catch (IOException) when (!ct.IsCancellationRequested)
                { throw new RelaisReceptionException("Connexion interrompue. Le téléchargement reste reprenable."); }
                if (read <= 0) break;
                if (read > end + 1 - file.Position) throw new InvalidDataException("Le téléchargement dépasse la plage publiée.");
                await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                if (file.Position - lastReported >= 4 * 1024 * 1024 || file.Position == model.Bytes)
                {
                    lastReported = file.Position;
                    received?.Report(lastReported);
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RelaisReceptionException("Le téléchargement ne reçoit plus de données. Relancez-le pour reprendre où il s’est arrêté.");
        }
        if (file.Position != end + 1) throw new RelaisReceptionException("Téléchargement interrompu. Relancez l’installation pour reprendre la réception.");
    }
}
