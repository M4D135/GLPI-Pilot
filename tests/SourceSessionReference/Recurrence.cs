using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Recurrence
{
    const string Home = "https://recurrence.invalid/glpi/";
    static JsonSerializerOptions Json => PilotApplication.Json;
    static readonly DateTimeOffset Stamp = new(2026, 1, 16, 15, 0, 0, TimeSpan.FromHours(1));
    static TicketReference Ref(string id) => new(id, Home + "front/ticket.form.php?id=" + id);
    static string Key(string id) => WorkplaceStore.TicketKey(Ref(id));
    sealed record ArchiveHolder(ExtractionResult Data, string Label);

    static string[] CommonHeaders() => new[] { "ID", "Titre", "Équipement", "Catégorie", "Créé le" };

    static void SetMappings(DashboardSettings settings, params (string, string)[] pairs)
    {
        settings.ColumnMappings.Clear();
        foreach (var (key, value) in pairs) settings.ColumnMappings[key] = value;
    }

    static ExtractionResult Build(string sourceUrl, DateTimeOffset extracted, bool complete, string[] headers, string[][] rows)
    {
        var data = SessionFixture.Data();
        data.Provenance.SourceKind = "browser";
        data.Provenance.RequestedUrl = data.SourceUrl = sourceUrl;
        data.ExtractedAt = extracted;
        data.Complete = complete;
        data.Headers = new List<string>(headers);
        data.Rows = new List<string[]>(rows);
        return data;
    }

    static Dictionary<string, int> MappingIndices(ExtractionResult data, DashboardSettings settings)
    {
        var columns = DashboardService.ResolveColumns(data.Headers, settings);
        int Column(string role) => columns.FirstOrDefault(column => column.Role == role)?.Index ?? -1;
        var map = new Dictionary<string, int>();
        void Add(string role)
        {
            var index = Column(role);
            if (index >= 0) map[role] = index;
        }
        Add("id");
        Add("title");
        Add("category");
        Add("created");
        return map;
    }

    public static async Task Run(string path)
    {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        var cases = new List<object>();
        foreach (var mode in new[] { "browser", "duplicate", "missing", "futureIdentical", "different", "ambiguousEquipment", "explicitEquipment", "minimal", "partialSkipped", "manySources", "unverified", "noSource" })
        {
            await using var f = new SessionFixture(loadResult: false);
            var root = Path.GetFullPath(f.Root);
            if (!string.Equals(AppPaths.TestDataRoot, root, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot), root, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile), Path.Combine(root, "settings.json"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Recurrence requires an isolated disposable profile");
            var workplace = Path.Combine(root, "workplace.json");
            if (File.Exists(workplace)) throw new InvalidDataException("A fresh fixture is required");
            var seed = new WorkplaceDocument();
            WorkplaceStore.Remember(seed, Ref("42"), "Titre du dossier", false);
            WorkplaceStore.Remember(seed, Ref("77"), "Fiche à relire", false);
            WorkplaceStore.Save(workplace, seed);
            var dashboard = f.App.Settings.Dashboard;
            f.App.Settings.PortalUrl = Home + "front/ticket.php";
            ExtractionResult current;
            var archives = new List<ArchiveHolder>();

            if (mode is "browser" or "unverified")
            {
                SetMappings(dashboard, ("id", "ID"), ("title", "Titre"), ("category", "Catégorie"), ("created", "Créé le"));
                current = Build(Home + "front/ticket.php", Stamp, true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "99", "Panne réseau", "PC-01", "Matériel", "09/01/2026 11:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "Matériel", "02/01/2026 10:00" },
                    new[] { "14", "Écran noir 24", "PC-03", "Réseau", "02/01/2026 10:00" },
                    new[] { "15", "Imprimante en panne", "PC-04", "Matériel", "02/01/2026" }
                });
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(-7), true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "99", "Panne réseau", "PC-01", "Matériel", "09/01/2026 11:00" },
                    new[] { "21", "Écran noir 24", "PC-05", "Matériel", "08/01/2026" },
                    new[] { "22", "Écran noir 24", "PC-06", "Matériel", "08/01/2026" },
                    new[] { "22", "Écran noir 24", "PC-06", "Matériel", "08/01/2026" }
                }), Stamp.AddDays(-7).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(-14), false, CommonHeaders(), new[]
                {
                    new[] { "13", "Écran noir 24", "PC-02", "Matériel", "02/01/2026 10:00" },
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "" },
                    new[] { "30", "Autre panne", "PC-01", "Réseau", "01/01/2026" }
                }), Stamp.AddDays(-14).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
            }
            else if (mode == "duplicate")
            {
                SetMappings(dashboard, ("id", "ID"), ("title", "Titre"), ("category", "Catégorie"), ("created", "Créé le"));
                current = Build(Home + "front/ticket.php", Stamp, true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "Matériel", "16/01/2026 09:00" }
                });
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(-7), true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "09/01/2026 09:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "Matériel", "09/01/2026 10:00" }
                }), Stamp.AddDays(-7).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
            }
            else if (mode == "missing")
            {
                SetMappings(dashboard, ("id", "ID"), ("title", "Titre"), ("category", "Catégorie"), ("created", "Créé le"));
                current = Build(Home + "front/ticket.php", Stamp, true, CommonHeaders(), new[]
                {
                    new[] { "43", "Autre dossier", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "44", "Autre dossier", "PC-02", "Matériel", "16/01/2026 09:00" }
                });
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(-7), true, CommonHeaders(), new[]
                {
                    new[] { "43", "Autre dossier", "PC-01", "Matériel", "09/01/2026 09:00" }
                }), Stamp.AddDays(-7).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
            }
            else if (mode == "futureIdentical")
            {
                SetMappings(dashboard, ("id", "ID"), ("title", "Titre"), ("category", "Catégorie"), ("created", "Créé le"));
                current = Build(Home + "front/ticket.php", Stamp, true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "Matériel", "16/01/2026 09:00" }
                });
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(-7), true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "09/01/2026 09:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "Matériel", "09/01/2026 09:00" }
                }), Stamp.AddDays(-7).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
                archives.Add(new(Build(Home + "front/ticket.php", Stamp, true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-99", "Matériel", "01/01/2020" }
                }), Stamp.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(1), true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-99", "Matériel", "01/01/2020" }
                }), Stamp.AddDays(1).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
            }
            else if (mode == "different")
            {
                SetMappings(dashboard, ("id", "ID"), ("title", "Titre"), ("category", "Catégorie"), ("created", "Créé le"));
                current = Build(Home + "other/front/ticket.php", Stamp, true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "Matériel", "16/01/2026 09:00" }
                });
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(-7), true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "09/01/2026 09:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "Matériel", "09/01/2026 09:00" }
                }), Stamp.AddDays(-7).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
            }
            else if (mode == "ambiguousEquipment")
            {
                SetMappings(dashboard, ("id", "ID"), ("title", "Titre"), ("category", "Catégorie"), ("created", "Créé le"));
                var headers = new[] { "ID", "Titre", "Équipement", "Matériel", "Catégorie", "Créé le" };
                current = Build(Home + "front/ticket.php", Stamp, true, headers, new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "99", "Panne réseau", "PC-01", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "PC-02", "Matériel", "16/01/2026 09:00" }
                });
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(-7), true, headers, new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "PC-01", "Matériel", "09/01/2026 09:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "PC-02", "Matériel", "09/01/2026 09:00" }
                }), Stamp.AddDays(-7).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
            }
            else if (mode == "explicitEquipment")
            {
                SetMappings(dashboard, ("id", "ID"), ("title", "Titre"), ("category", "Catégorie"), ("created", "Créé le"));
                var headers = new[] { "ID", "Titre", "Équipement", "Matériel affecté", "Catégorie", "Créé le" };
                current = Build(Home + "front/ticket.php", Stamp, true, headers, new[]
                {
                    new[] { "42", "Écran noir 24", "PC-A", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "99", "Panne réseau", "PC-A", "PC-99", "Matériel", "16/01/2026 09:00" },
                    new[] { "13", "Autre titre", "PC-B", "PC-01", "Matériel", "16/01/2026 09:00" }
                });
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(-7), true, headers, new[]
                {
                    new[] { "42", "Écran noir 24", "PC-A", "PC-01", "Matériel", "09/01/2026 09:00" }
                }), Stamp.AddDays(-7).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
            }
            else if (mode == "minimal")
            {
                SetMappings(dashboard, ("id", "ID"), ("title", "Titre"));
                var headers = new[] { "ID", "Titre" };
                current = Build(Home + "front/ticket.php", Stamp, true, headers, new[]
                {
                    new[] { "42", "Écran noir 24" },
                    new[] { "71", "Écran noir 24" },
                    new[] { "72", "Écran noir 99" }
                });
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(-7), true, headers, new[]
                {
                    new[] { "42", "Écran noir 24" },
                    new[] { "71", "Écran noir 24" }
                }), Stamp.AddDays(-7).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
            }
            else if (mode == "partialSkipped")
            {
                SetMappings(dashboard, ("id", "ID"), ("title", "Titre"), ("category", "Catégorie"), ("created", "Créé le"));
                current = Build(Home + "front/ticket.php", Stamp, true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "Matériel", "16/01/2026 09:00" }
                });
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(-7), true, new[] { "ID", "Équipement", "Catégorie", "Créé le" }, new[]
                {
                    new[] { "42", "PC-01", "Matériel", "09/01/2026 09:00" }
                }), Stamp.AddDays(-7).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
                archives.Add(new(Build(Home + "front/ticket.php", Stamp.AddDays(-14), false, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "02/01/2026 09:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "Matériel", "02/01/2026 09:00" }
                }), Stamp.AddDays(-14).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
            }
            else if (mode == "manySources")
            {
                SetMappings(dashboard, ("id", "ID"), ("title", "Titre"), ("category", "Catégorie"), ("created", "Créé le"));
                current = Build(Home + "front/ticket.php", Stamp, true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "16/01/2026 09:00" },
                    new[] { "13", "Écran noir 24", "PC-02", "Matériel", "16/01/2026 09:00" }
                });
                for (var i = 1; i <= 25; i++)
                {
                    var extracted = Stamp.AddDays(-i);
                    archives.Add(new(Build(Home + "front/ticket.php", extracted, true, CommonHeaders(), new[]
                    {
                        new[] { "42", "Écran noir 24", "PC-01", "Matériel", "16/01/2026 09:00" },
                        new[] { "13", "Écran noir 24", "PC-02", "Matériel", "16/01/2026 09:00" }
                    }), extracted.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
                }
            }
            else
            {
                SetMappings(dashboard, ("id", "ID"), ("title", "Titre"), ("category", "Catégorie"), ("created", "Créé le"));
                current = Build(Home + "front/ticket.php", Stamp, true, CommonHeaders(), new[]
                {
                    new[] { "42", "Écran noir 24", "PC-01", "Matériel", "16/01/2026 09:00" }
                });
            }

            if (mode == "unverified") current.Provenance.ScopeVerified = false;
            f.App.Settings.History.RetentionDays = 3650;
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            f.App.UseOperatorFixture("tech");
            if(mode!="noSource") f.App.LoadSessionFixture(current);
            var revision=f.App.Revision;
            var snapshots=new SnapshotStore(Path.Combine(root,"history"));
            // Also exercise a saved record with an incorrect site under the
            // same search key. Analysis itself must verify the installation.
            foreach(var arch in archives) snapshots.Save(arch.Data,f.App.Settings,sourceKeyOverride:SnapshotStore.SourceKey(current));
            if (snapshots.List().Count != archives.Count) throw new InvalidDataException("An archive disappeared before the comparison");
            var calls = new List<object>();
            async Task Step(object input,string role="tech")
            {
                f.App.UseOperatorFixture(role);f.Events.Clear();
                JsonElement? result=null;string error="";
                try{result=await f.Call("workplace.ticket.recurrence",input);}
                catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException){error=e.Message;}
                if(f.App.Revision!=revision||f.Events.Any(e=>e.Name.StartsWith("workplace.enrichment.",StringComparison.Ordinal)))
                    throw new InvalidDataException("Recurrence changed the active source");
                if(WorkplaceStore.Load(workplace).Tickets.Count!=2)throw new InvalidDataException("Unexpected change to the ticket list");
                calls.Add(new{role,input,error,result});
            }
            await Step(new{ticketKey=Key("42")});
            if(mode=="browser"){
                await Step(new{ticketKey=Key("42")},"user");
                await Step(new{ticketKey=Key("42"),equipmentColumn="Équipement"},"admin");
                await Step(new{ticketKey=Key("77")});
                await Step(new{ticketKey=Key("99")});
                await Step(new{ticketKey=123});
                await Step(new{ticketKey=Key("42"),equipmentColumn=2});
                await Step(new{ticketKey=Key("42"),equipmentColumn="Inconnu"});
            }
            if(mode is "ambiguousEquipment" or "explicitEquipment"){
                await Step(new{ticketKey=Key("42"),equipmentColumn="Matériel affecté"});
                await Step(new{ticketKey=Key("42"),equipmentColumn="Équipement"});
            }
            cases.Add(new
            {
                mode,
                revision,
                doc = new
                {
                    tickets = WorkplaceStore.Load(workplace).Tickets.Select(ticket => new { ticket.Key, ticket.Id, ticket.Url, ticket.Title, ticket.Notes, ticket.Offline }).ToArray()
                },
                headers = current.Headers.ToArray(),
                rows = current.Rows.ToArray(),
                verified = current.Provenance.SearchVerified && current.Provenance.ScopeVerified,
                complete = current.Complete,
                extractedAt = current.ExtractedAt,
                sourceUrl = current.SourceUrl,
                columnMappings = dashboard.ColumnMappings,
                archives = archives.Select(archive => new
                {
                    headers = archive.Data.Headers.ToArray(),
                    rows = archive.Data.Rows.ToArray(),
                    complete = archive.Data.Complete,
                    extractedAt = archive.Data.ExtractedAt,
                    sourceUrl = archive.Data.SourceUrl,
                    mapping = MappingIndices(archive.Data, dashboard),
                    label = archive.Label
                }).ToArray(),
                calls
            });
        }
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(output, new { cases }, Json);
    }
}
