using System;
using System.Collections.Generic;

internal sealed class ControlCommandRouter
{
    private readonly Dictionary<string, Func<HololensCommand, string, Dictionary<string, object>>> handlers =
        new(StringComparer.OrdinalIgnoreCase);

    public void Register(string commandType, Func<HololensCommand, string, Dictionary<string, object>> handler)
    {
        if (string.IsNullOrWhiteSpace(commandType))
        {
            throw new ArgumentException("commandType is required", nameof(commandType));
        }
        if (handler == null)
        {
            throw new ArgumentNullException(nameof(handler));
        }
        handlers[commandType] = handler;
    }

    public bool TryDispatch(HololensCommand command, string actionId, out Dictionary<string, object> response)
    {
        response = null;
        if (command == null || string.IsNullOrWhiteSpace(command.type))
        {
            return false;
        }

        if (!handlers.TryGetValue(command.type, out var handler))
        {
            return false;
        }

        response = handler(command, actionId) ?? new Dictionary<string, object>();
        return true;
    }
}
