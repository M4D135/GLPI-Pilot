internal static class TourProviders
{
    public static Task Run(string path) => TourJournal.Run(path, providers:true);
}
