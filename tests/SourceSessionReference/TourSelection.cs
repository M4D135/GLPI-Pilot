internal static class TourSelection
{
    public static Task Run(string path) => TourJournal.Run(path, selection:true);
}
