internal static class TourStates
{
    public static Task Run(string path) => TourJournal.Run(path, states:true);
}
