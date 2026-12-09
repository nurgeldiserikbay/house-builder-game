namespace HouseBuilder.Core.Tests
{
    /// <summary>Shared world pieces for tests that build walls (walls need a foundation since IMP-14, STR-T01).</summary>
    internal static class TestWorlds
    {
        public const string FoundationId = "00000000-0000-4000-8000-0000000000f0";

        /// <summary>A 20 x 20 m foundation, top at <paramref name="elevation"/> (default 0) and 300 mm thick, under <paramref name="buildingId"/>.</summary>
        public static string Foundation(string buildingId, long elevation = 0) =>
            ",{\"entityId\":\"" + FoundationId + "\",\"kind\":\"foundation\",\"ownerId\":\"" + buildingId + "\"," +
            "\"polygon\":[{\"xMm\":\"0\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"20000\"},{\"xMm\":\"0\",\"zMm\":\"20000\"}]," +
            "\"thicknessMm\":\"300\",\"elevationMm\":\"" + elevation + "\",\"definitionRef\":{\"id\":\"game.base.foundation.concrete\",\"version\":1},\"components\":[]}";
    }
}
