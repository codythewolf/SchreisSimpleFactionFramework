using System;
using System.Linq;
using Vintagestory.API.Server;

namespace FactionFramework;

public class RecoveryRequiredException : InvalidOperationException
{
    public RecoveryRequiredException(string message, Exception? cause = null) : base(message, cause) { }
    public static bool Contains(Exception error) => error is RecoveryRequiredException
        || (error is AggregateException aggregate && aggregate.InnerExceptions.Any(Contains))
        || (error.InnerException != null && Contains(error.InnerException));
}

// Error wording is diagnostic only. Callers use this type to preserve uncertain outcomes.
public sealed class OperationRollbackException : RecoveryRequiredException
{
    public Exception OperationError { get; }
    public Exception RollbackError { get; }
    public OperationRollbackException(string message, Exception operationError, Exception rollbackError)
        : base(message, new AggregateException(operationError, rollbackError))
    { OperationError = operationError; RollbackError = rollbackError; }
    public static bool ContainsRollback(Exception error) => error is OperationRollbackException
        || (error is AggregateException aggregate && aggregate.InnerExceptions.Any(ContainsRollback))
        || (error.InnerException != null && ContainsRollback(error.InnerException));
}

internal static class WorldRegisterCommit
{
    // StoreData can accept a write and then throw. Restore and verify before reporting rejection.
    internal static void Store(ICoreServerAPI api, string key, byte[] candidate, byte[] previous)
    {
        try { api.WorldManager.SaveGame.StoreData(key, candidate); }
        catch (Exception operation)
        {
            try
            {
                api.WorldManager.SaveGame.StoreData(key, previous);
                var restored = api.WorldManager.SaveGame.GetData(key);
                if (restored == null || !restored.SequenceEqual(previous))
                    throw new InvalidOperationException("Stored register does not match the restoration snapshot.");
            }
            catch (Exception rollback)
            { throw new OperationRollbackException("Register restoration could not be established; administrator review required.", operation, rollback); }
            throw;
        }
    }
}
