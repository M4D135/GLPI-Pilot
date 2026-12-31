internal static class TourChanges
{
    public static Task Run(string path) => TourJournal.Run(path, adjustments: true);
}
