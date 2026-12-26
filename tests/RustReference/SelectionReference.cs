using System.Text;

namespace GlpiPilot.Core;

// Run the unmodified selection and shortlist functions against real directories
// in this test process. Only file sizes change, so the fixtures fit in a few KiB.
internal static partial class RelaisModelCatalog
{
    internal static List<object> SelectionCases()
    {
        var root = Directory.CreateTempSubdirectory("GLPI-Pilot-Simulation-");
        var original = Models.ToArray();
        try
        {
            using var scope = AppPaths.EnterSimulation(root.FullName);
            var pack = Path.Combine(root.FullName, "empty-pack");
            Directory.CreateDirectory(ManagedDirectory);
            var data = new byte[64];
            "GGUF"u8.CopyTo(data);
            data[4] = 3;
            data[8] = data[16] = 1;
            for (int i = 0; i < Models.Length; i++)
                Models[i] = original[i] with {
                    Bytes = data.Length,
                    AdditionalFiles = original[i].AdditionalFiles.Select(p => p with { Bytes = data.Length }).ToArray()
                };
            const long total = 32L << 30, available = 25L << 30;
            var result = new List<object>();
            void Run(string? choice, string[] installed, string? damaged = null)
            {
                foreach (var file in Directory.GetFiles(ManagedDirectory)) File.Delete(file);
                if (choice is null) File.Delete(ChoicePath);
                else File.WriteAllText(ChoicePath, choice, new UTF8Encoding(false));
                foreach (var id in installed)
                    foreach (var part in Language(id).Files)
                        File.WriteAllBytes(Path.Combine(ManagedDirectory, part.FileName), data);
                if (damaged != null)
                    File.WriteAllBytes(Path.Combine(ManagedDirectory, Language(damaged).FileName), "bad"u8.ToArray());
                var rows = List(pack, (total, available));
                result.Add(new {
                    choice, installed, damaged, total, available,
                    selected = SelectedId(pack), shortlist = Shortlist(rows)
                });
            }
            Run(null, []);
            Run("absent", []);
            var all = Models.Select(m => m.Id).ToArray();
            foreach (var id in all)
            {
                Run(id, all);
                Run(null, [id]);
                Run(id, [], id);
            }
            for (int i = 0; i < Preferred.Length; i++) Run("absent", Preferred[i..]);
            Run(" \t" + MediumId + "\r\n", all);
            Run("\uFEFF" + MediumId, all);
            Run(MediumId.PadRight(128), all);
            Run(MediumId.PadRight(129), all);
            Run(MediumId.ToUpperInvariant(), all);
            Run(Qwen4Id, [MediumId], Qwen4Id);
            return result;
        }
        finally
        {
            original.CopyTo(Models, 0);
            root.Delete(recursive: true);
        }
    }
}
