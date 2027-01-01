// Calls the unmodified C# runtime on the isolated SessionFixture. It must not
// navigate, start the browser, open a real profile or use registered accounts.
using System.Text.Json;
if (args.Length==2 && args[0]=="--mapping") {await Mapping.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--people") {await People.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--boards") {await Boards.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--quality") {await Quality.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--queries") {await Queries.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--packs") {await Packs.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--layouts") {await Layouts.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--slides") {await Slides.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--differences") {await Differences.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--weather") {await Weather.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--calendar") {await CalendarProbe.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--calendartickets") {await CalendarTickets.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--agenda") {await Agenda.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--agendaresources") {await AgendaResources.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--agendatime") {await AgendaTime.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--thresholds") {await Thresholds.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--indicatorcatalog") {await IndicatorCatalog.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--participation") {await Participation.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--agendaexports") {await AgendaExports.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--agendaslots") {await AgendaSlots.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--matrices") {await Matrices.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--workload") {await Workload.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--coverage") {await Coverage.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--technicianfiles") {await TechnicianFiles.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--personal") {await Personal.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--scopechoices") {await ScopeChoices.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--intelligence") {await Intelligence.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--adapters") {await Adapters.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--inspection") {await Inspection.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--details") {await Details.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--transfers") {await Transfers.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--recheck") {await Recheck.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--confirmation") {await Confirmation.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--alertport") {await AlertPort.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--fillqueue") {await FillQueue.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--recurrence") {await Recurrence.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--archivebook") {await ArchiveBook.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--terrainbook") {await TerrainBook.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--comparereceipts") {await CompareReceipts.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--browsercache") {await BrowserCache.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--browserchoices") {await BrowserChoices.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--collectionplanner") {await ScopePlanner.Run(args[1], withJournal:true);return;}
if (args.Length==2 && args[0]=="--scopeplanner") {await ScopePlanner.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--populationbook") {await PopulationBook.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--readreceipts") {await ReadReceipts.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--terraincsv") {await TerrainCsv.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--calendarclashes") {await CalendarClashes.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--longview") {await LongView.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--calendareditor") {await CalendarEditor.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--terraindecisions") {await TerrainDecisions.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--calendarcoverage") {await CalendarCoverage.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourservices") {await TourServices.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--calendaradvice") {await CalendarAdvice.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourjournal") {await TourJournal.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourschedule") {await TourScheduleChecks.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourchanges") {await TourChanges.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--terrainimpacts") {await TerrainImpacts.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourselection") {await TourSelection.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--libraryshelf") {await LibraryShelf.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--captureledger") {await CaptureLedger.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--relaismemorybook") {await RelaisMemoryBook.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourgrouping") {await TourGrouping.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--relaisexam") {await RelaisExam.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourassignment") {await TourAssignment.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourstaffing") {await TourStaffing.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourstates") {await TourStates.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--titleindex") {await TitleIndex.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--relaiscopies") {await RelaisCopies.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--relaisguides") {await RelaisGuides.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourproviders") {await TourProviders.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourbriefing") {await TourBriefing.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tourresponses") {await TourResponses.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--relaisworkbooks") {await RelaisWorkbooks.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--relaispreparation") {await RelaisPreparation.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--fieldcatalogue") {await FieldCatalogue.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--fielddesk") {await FieldDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--updatedesk") {await UpdateDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--fieldprint") {await FieldPrint.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--fieldvisits") {await FieldVisits.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--mapdesk") {await MapDesk.Run(args[1]);return;}
if (args.Length==2 && args[0] is "--savedrunning" or "--savedpaused" or "--savedstopped" or "--savedinterrupted")
{
    await CollectionDesk.Run(args[1],true,args[0]["--saved".Length..]);
    return;
}
if (args.Length==2 && args[0]=="--collectionlimits") {await CollectionLimits.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--collectionresume") {await CollectionResume.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--savedcollection") {await CollectionDesk.Run(args[1],true);return;}
if (args.Length==2 && args[0]=="--collectiondesk") {await CollectionDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--collectionrecovery") {await CollectionRecovery.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--launchdesk") {await LaunchDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tiledesk") {await TileDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--opencodehp") {await OpenCodeHp.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--harnessdesk") {await HarnessDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--ocrdesk") {await OcrDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--identitybook") {await IdentityBook.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--receiptrecovery") {await ReceiptRecovery.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--sourcedesk") {await SourceDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--collectdesk") {await CollectDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--calendarfaults") {await CalendarFaults.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--exchangedesk") {await CalendarFaults.Run(args[1],true);return;}
if (args.Length==2 && args[0]=="--retentiondesk") {await RetentionDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--mapexport") {await MapExport.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--librarytotal") {await LibraryTotal.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--calendarroles") {await CalendarRoles.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--routinedesk") {await RoutineDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--calendarroutes") {await CalendarRoutes.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--alertseries") {await AlertSeries.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--calendarpairs") {await CalendarPairs.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--calendarclock") {await CalendarClock.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--alertdesk") {await AlertDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--queryedits") {await QueryEdits.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--teamdesk") {await TeamDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--relaydesk") {await RelayDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--offlinecollection") {await OfflineCollection.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--querylinks") {await QueryLinks.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--querydesk") {await QueryDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--displaydesk") {await DisplayDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--recordsdesk") {await RecordsDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--jobsdesk") {await JobsDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--techbackupdesk") {await BackupDesk.Run(args[1], technicianOnly: true);return;}
if (args.Length==2 && args[0]=="--backupdesk") {await BackupDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--sitedesk") {await SiteDesk.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--receipts") {await Receipts.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--panels") {await Panels.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--drafting") {await Drafting.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--observed") {await Observed.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--waiting") {await Waiting.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--opening") {await Opening.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--sections") {await Sections.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--tabs") {await Tabs.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--day") {await Day.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--planning") {await Planning.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--overview") {await Overview.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--agendachanges") {await AgendaChanges.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--chronology") {await Chronology.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--choice") {await People.Run(args[1],true);return;}
if (args.Length==2 && args[0]=="--exports") {await Exports.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--history") {await History.Run(args[1]);return;}
if (args.Length==2 && args[0]=="--views") {await Views.Run(args[1]);return;}
if (args.Length != 1 || File.Exists(args[0])) throw new ArgumentException("Expected a new output file");
var steps=new List<object>();
foreach (var loaded in new[]{false,true}){
    await using var f=new SessionFixture(loadResult:loaded);
    var baseline=f.App.Revision;
    foreach(var keys in new[]{new[]{"group:B","group:A","group:B"},new[]{"group:A","group:B"},new[]{"group:C"}}){
        f.Events.Clear();
        var result=await f.Call("dashboard.selection.remember",new{businessView="groups",selection=new{focusKeys=keys}});
        var state=await f.Call("dashboard.selection.get",new{businessView="groups"});
        var selection=state.GetProperty("selection").GetProperty("focusKeys");
        var saved=result.GetProperty("saved").GetBoolean();
        var delta=f.App.Revision-baseline;
        var notifications=f.Events.Select(e=>e.Name).Where(s=>s=="settings.changed"||s=="session.changed").ToArray();
        if (result.GetProperty("revision").GetInt64()!=f.App.Revision)throw new InvalidDataException("Stale response");
        Console.WriteLine($"saved={saved}, delta={delta}, events={string.Join(',',notifications)}");
        steps.Add(new{loaded,keys,saved,selection,delta,notifications});
    }
    if(loaded){
        await f.Call("queries.fields",new{revision=f.App.Revision,search="Titre"});
        foreach(var remove in new[]{false,true}){
            var model=await f.Call("dashboard.get",new{businessView="weather"});
            var widget=model.GetProperty("widgets").EnumerateArray().First(w=>w.TryGetProperty("weatherSelection",out var a) && a.ValueKind==JsonValueKind.Object && a.GetProperty("canEdit").GetBoolean());
            f.Events.Clear();
            var response=await f.Call(remove?"dashboard.weatherSelection.remove":"dashboard.weatherSelection.save",new{
                runId=model.GetProperty("runId"), revision=f.App.Revision, widgetId=widget.GetProperty("id"),
                mode="selection",unit="count",denominatorKey="selection-active",warningValue=3,criticalValue=5,lowerIsBetter=true
            });
            var delta=f.App.Revision-baseline;
            var notifications=f.Events.Select(e=>e.Name).Where(s=>s=="settings.changed"||s=="session.changed").ToArray();
            steps.Add(new{loaded,remove,saved=response.GetProperty("saved"),delta,notifications});
        }
    }
}
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(steps,new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
