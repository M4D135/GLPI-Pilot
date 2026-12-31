internal static class TerrainImpacts
{
    public static Task Run(string path) => TerrainDecisions.Run(path, withTour: true);
}
