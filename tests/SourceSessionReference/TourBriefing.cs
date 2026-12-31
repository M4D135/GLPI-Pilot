internal static class TourBriefing
{
    public static Task Run(string path) => TourJournal.Run(path, briefing:true);
}
