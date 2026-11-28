using System.Reflection;
using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.Hosting;

/// <summary>
/// Reflection-based discovery of <see cref="IServiceWorker"/> implementations in the
/// <c>DeviceControl.Service.Windows</c> assembly.
/// </summary>
/// <remarks>
/// <para>
/// <b>How later tasks plug in.</b> Add a top-level public class with a public parameterless
/// constructor that implements <see cref="IServiceWorker"/>. That is the whole contract:
/// M2-2 (IPC server), M2-3 (state), M2-4 (mic guard), and M2-5 (recovery) do not edit any
/// file under <c>Hosting/</c>. This keeps the host stable while privileged features land.
/// </para>
/// <para>
/// <b>Determinism.</b> Workers are ordered by <see cref="Type.FullName"/> using an ordinal
/// comparison, so start and stop order do not depend on metadata order or the file system.
/// </para>
/// <para>
/// <b>Isolation.</b> A missing constructor, a throwing constructor, a type-load failure, or
/// an unreadable assembly is logged and skipped. Discovery never throws; a bad worker cannot
/// stop the service from starting.
/// </para>
/// </remarks>
public static class ServiceWorkerCatalog
{
    /// <summary>
    /// Discovers and constructs every eligible worker.
    /// </summary>
    /// <param name="logger">The service log used for discovery results and isolated failures.</param>
    /// <returns>
    /// Constructed workers in deterministic order, or an empty list when none are eligible.
    /// Never null and never throws.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="logger"/> is null.</exception>
    public static IReadOnlyList<IServiceWorker> Discover(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        var assembly = typeof(ServiceWorkerCatalog).Assembly;
        logger.Debug(
            "Discovering service workers in " + assembly.GetName().Name + ".",
            "service.workers.discovery");

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            logger.Warning(
                "Worker discovery could not load every type: " + Describe(exception) + "; using the types that loaded.",
                "service.workers.discovery_partial");
            types = LoadedTypes(exception);
        }
        catch (Exception exception)
        {
            logger.Error(
                "Worker discovery failed to read the assembly: " + Describe(exception) + "; continuing with no workers.",
                "service.workers.discovery_failed");
            return Array.Empty<IServiceWorker>();
        }

        var candidates = new List<Type>();
        foreach (var type in types)
        {
            if (IsCandidate(type))
            {
                candidates.Add(type);
            }
        }

        candidates.Sort(static (left, right) => string.CompareOrdinal(NameOf(left), NameOf(right)));

        var workers = new List<IServiceWorker>(candidates.Count);
        foreach (var type in candidates)
        {
            var name = NameOf(type);
            try
            {
                if (Activator.CreateInstance(type) is IServiceWorker worker)
                {
                    workers.Add(worker);
                    logger.Info("Discovered service worker: " + name + ".", "service.worker.discovered");
                }
                else
                {
                    logger.Warning(
                        "Worker discovery skipped " + name + ": the constructor did not return an IServiceWorker.",
                        "service.worker.discovery_failed");
                }
            }
            catch (Exception exception)
            {
                logger.Warning(
                    "Worker discovery skipped " + name + ": " + Describe(exception) + ".",
                    "service.worker.discovery_failed");
            }
        }

        logger.Info(
            "Worker discovery complete: " + workers.Count + " worker(s).",
            "service.workers.discovered");
        return workers;
    }

    private static bool IsCandidate(Type? type)
    {
        if (type is null || !type.IsVisible || type.IsAbstract || type.IsGenericTypeDefinition)
        {
            return false;
        }

        if (!typeof(IServiceWorker).IsAssignableFrom(type))
        {
            return false;
        }

        return type.GetConstructor(Type.EmptyTypes) is not null;
    }

    private static Type[] LoadedTypes(ReflectionTypeLoadException exception)
    {
        var loaded = new List<Type>(exception.Types.Length);
        foreach (var type in exception.Types)
        {
            if (type is not null)
            {
                loaded.Add(type);
            }
        }

        return loaded.ToArray();
    }

    private static string NameOf(Type type) => type.FullName ?? type.Name;

    private static string Describe(Exception exception)
    {
        if (exception is TargetInvocationException { InnerException: { } inner })
        {
            return inner.GetType().Name + ": " + inner.Message;
        }

        return exception.GetType().Name + ": " + exception.Message;
    }
}
