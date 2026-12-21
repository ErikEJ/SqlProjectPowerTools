using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using DacFXToolLib.Common;

namespace SqlProjectsPowerTools;

public static class ResultDeserializer
{
    public static VisualCompareResult BuildVisualCompareResult(string jsonFilePath)
    {
        var result = File.ReadAllText(jsonFilePath, Encoding.UTF8);

        if (TryRead(result, out VisualCompareResult deserialized))
        {
            return deserialized;
        }

        throw new InvalidOperationException($"Unable to deserialize visual compare result from file: {jsonFilePath}");
    }

    public static ProjectUpdatePreview BuildProjectUpdatePreview(string jsonFilePath)
    {
        var json = File.ReadAllText(jsonFilePath, Encoding.UTF8);
        return TryRead(json, out ProjectUpdatePreview result)
            ? result
            : throw new InvalidOperationException($"Unable to deserialize project update preview: {jsonFilePath}");
    }

    public static ProjectUpdateResult BuildProjectUpdateResult(string jsonFilePath)
    {
        var json = File.ReadAllText(jsonFilePath, Encoding.UTF8);
        return TryRead(json, out ProjectUpdateResult result)
            ? result
            : throw new InvalidOperationException($"Unable to deserialize project update result: {jsonFilePath}");
    }

    public static IList<IssueTypeModel> BuildRulesResult(string jsonFilePath)
    {
        var json = File.ReadAllText(jsonFilePath, Encoding.UTF8);

        if (TryRead(json, out List<IssueTypeModel> deserialized))
        {
            return deserialized;
        }

        throw new InvalidOperationException($"Unable to deserialize rules result from file: {jsonFilePath}");
    }

    public static IList<TableModel> BuildTableResult(string output)
    {
        var resultParts = output.Split(["Result:" + Environment.NewLine], StringSplitOptions.None);
        if (resultParts.Length == 2 && TryRead(resultParts[1], out List<TableModel> deserialized))
        {
            return deserialized;
        }

        var errorParts = output.Split(["Error:" + Environment.NewLine], StringSplitOptions.None);
        if (errorParts.Length == 2)
        {
            throw new InvalidOperationException("Table list error: " + Environment.NewLine + errorParts[1]);
        }

        throw new InvalidOperationException($"Table list error: Unable to launch external process: {Environment.NewLine + output}");
    }

    public static string BuildDiagramResult(string output)
    {
        var resultParts = output.Split(["Result:" + Environment.NewLine], StringSplitOptions.None);
        if (resultParts.Length == 2)
        {
            return resultParts[1].Trim();
        }

        var errorParts = output.Split(["Error:" + Environment.NewLine], StringSplitOptions.None);
        if (errorParts.Length == 2)
        {
            throw new InvalidOperationException("Result error: " + Environment.NewLine + errorParts[1]);
        }

        throw new InvalidOperationException($"Launch error: Unable to launch external process: {Environment.NewLine + output}");
    }

    private static bool TryRead<T>(string options, out T deserialized)
        where T : class, new()
    {
        try
        {
            var ms = new MemoryStream(Encoding.UTF8.GetBytes(options));
            var ser = new DataContractJsonSerializer(typeof(T));
            deserialized = ser.ReadObject(ms) as T;
            ms.Close();
            return true;
        }
        catch
        {
            deserialized = null;
            return false;
        }
    }
}