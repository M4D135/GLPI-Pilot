internal static class TourAssignment
{
    public static Task Run(string path) => TourJournal.Run(path, assignment:true);
}
