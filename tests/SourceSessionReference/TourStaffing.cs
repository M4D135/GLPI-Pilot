internal static class TourStaffing
{
    public static Task Run(string path) => TourJournal.Run(path, assignment:true, staffing:true);
}
