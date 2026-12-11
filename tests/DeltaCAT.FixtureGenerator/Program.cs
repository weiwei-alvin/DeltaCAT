using System.Text.Json;
using DeltaCAT.FixtureGenerator;

var outputDir = args.Length > 0
    ? Path.GetFullPath(args[0])
    : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "synthetic"));

var hashes = SyntheticFixtureGenerator.GenerateAllFixtures(outputDir);
var json = JsonSerializer.Serialize(hashes, new JsonSerializerOptions { WriteIndented = true });
Console.WriteLine($"Generated {hashes.Count} synthetic fixtures in {outputDir}");
Console.WriteLine(json);
