internal static class TourScheduleChecks
{
    public static Task Run(string path) => TourJournal.Run(path, planning: true);
}
