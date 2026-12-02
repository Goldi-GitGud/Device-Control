using System.Reflection;
using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.Hosting;

public static class ServiceWorkerCatalog
{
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
