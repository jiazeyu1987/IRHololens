using System.Collections.Generic;

internal static class ControlResponseBuilder
{
    public static Dictionary<string, object> DefaultOk(string type)
    {
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = type ?? string.Empty
        };
    }

    public static Dictionary<string, object> AckDone(string type)
    {
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = type ?? string.Empty,
            ["status"] = "done"
        };
    }

    public static Dictionary<string, object> AckFailed(string type, string error)
    {
        return new Dictionary<string, object>
        {
            ["ok"] = false,
            ["type"] = type ?? string.Empty,
            ["status"] = "failed",
            ["error"] = string.IsNullOrWhiteSpace(error) ? "unknown_error" : error
        };
    }

    public static Dictionary<string, object> MinimalError(string error)
    {
        return new Dictionary<string, object>
        {
            ["ok"] = false,
            ["error"] = string.IsNullOrWhiteSpace(error) ? "unknown_error" : error
        };
    }
}
