using System.Reflection;

namespace DeviceControl.Core.Actions;

public static class HandlerProviderDiscovery
{
    public static IReadOnlyList<IActionHandlerProvider> Discover(
        Assembly assembly,
        Action<string>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var report = diagnostics ?? NoDiagnostics;

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            types = exception.Types.Where(type => type is not null).Select(type => type!).ToArray();
            Write(report, "handler provider discovery skipped "
                + exception.LoaderExceptions.Length + " unloadable type(s): "
                + string.Join("; ", exception.LoaderExceptions
                    .Where(loaderException => loaderException is not null)
                    .Select(loaderException => loaderException!.Message)));
        }

        var candidates = types
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .Where(type => typeof(IActionHandlerProvider).IsAssignableFrom(type))
            .Where(type => type.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(type => type.FullName, StringComparer.Ordinal);

        var providers = new List<IActionHandlerProvider>();
        foreach (var type in candidates)
        {
            try
            {
                if (Activator.CreateInstance(type) is IActionHandlerProvider provider)
                {
                    providers.Add(provider);
                }
            }
            catch (Exception exception)
            {
                // A broken provider must not prevent the app from starting; other
                // providers and the unavailable-action fallback still work.
                Write(
                    report,
                    "handler provider " + type.FullName + " was skipped: "
                        + exception.GetType().Name + ": " + exception.Message);
            }
        }

        return providers;
    }

    private static void NoDiagnostics(string message) => _ = message;

    private static void Write(Action<string> report, string message)
    {
        try
        {
            report(message);
        }
        catch (Exception)
        {
            // Diagnostics must never break discovery.
        }
    }
}
