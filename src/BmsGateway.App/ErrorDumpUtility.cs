using System.Text.Json;
using System.Text.Json.Nodes;

namespace BmsGateway.App;

public static class ErrorDumpUtility
{
    /// <summary>
    /// Removes all files in the /Error folder.
    /// </summary>
    public static void RemoveError()
    {
        string rootDir = AppContext.BaseDirectory;
        string targetDirectory = Path.Combine(rootDir, "Error");
        string targetFilePath = Path.Combine(targetDirectory, "Error.json");

        try
        {
            File.Delete(targetFilePath);
            Directory.Delete(targetDirectory);
        }
        catch (Exception)
        {
            Console.WriteLine("Couldn't remove error file and/or error folder.");
        }
    }
    /// <summary>
    /// Looks up a specific error key from Description.json
    /// and dumps the result into a specified folder in the application root.
    /// </summary>
    /// <param name="errorKey">The specific error key to look up (e.g., "E001 - Cert missing")</param>
    /// <param name="outputFolderName">Name of the folder in root directory</param>
    /// <param name="outputFileName">Name of the generated JSON file</param>
    public static void DumpErrorContext(string errorKey, string outputFolderName = "Error", string outputFileName = "Error.json")
    {
        // 1. Resolve application root directory
        string rootDir = AppContext.BaseDirectory;
        string descriptionPath = Path.Combine(rootDir, "Description.json");
        string targetDirectory = Path.Combine(rootDir, outputFolderName);
        string targetFilePath = Path.Combine(targetDirectory, outputFileName);

        // Ensure the target output folder exists
        Directory.CreateDirectory(targetDirectory);

        // 2. Read and parse Description.json
        if (!File.Exists(descriptionPath))
        {
            throw new FileNotFoundException($"The Description.json file could not be found at: {descriptionPath}");
        }

        string jsonContent = File.ReadAllText(descriptionPath);
        var descriptionObj = JsonNode.Parse(jsonContent)?.AsObject()
            ?? throw new InvalidOperationException("Description.json is invalid or empty.");

        // 3. Look up the specific error key
        if (!descriptionObj.TryGetPropertyValue(errorKey, out var descriptionNode) || descriptionNode == null)
        {
            throw new KeyNotFoundException($"The error key '{errorKey}' was not found in Description.json.");
        }

        // 4. Construct the output object for this single error
        var details = descriptionNode.DeepClone()?.AsObject() ?? [];

        var outputObj = new JsonObject
        {
            [errorKey] = details
        };

        // 5. Serialize with indentation and write to file
        var serializeOptions = new JsonSerializerOptions { WriteIndented = true };
        string finalJson = outputObj.ToJsonString(serializeOptions);

        File.WriteAllText(targetFilePath, finalJson);
    }

    public static void DumpHealthContext(JsonNode healthNode)
    {
        string rootDir = AppContext.BaseDirectory;
        string targetDirectory = Path.Combine(rootDir, "Health");
        string targetFilePath = Path.Combine(targetDirectory, "health.json");

        Directory.CreateDirectory(targetDirectory);

        var serializeOptions = new JsonSerializerOptions { WriteIndented = true };
        string finalJson = healthNode.ToJsonString(serializeOptions);

        File.WriteAllText(targetFilePath, finalJson);
    }

    /// <summary>
    /// Removes all files in the /Health folder.
    /// </summary>
    public static void RemoveHealth()
    {
        string rootDir = AppContext.BaseDirectory;
        string targetDirectory = Path.Combine(rootDir, "Health");
        string targetFilePath = Path.Combine(targetDirectory, "health.json");

        try
        {
            File.Delete(targetFilePath);
            Directory.Delete(targetDirectory);
        }
        catch (Exception)
        {
            Console.WriteLine("Couldn't remove health file and/or health folder.");
        }
    }
}