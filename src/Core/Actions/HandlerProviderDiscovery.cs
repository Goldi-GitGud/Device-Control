using System.Reflection;

namespace DeviceControl.Core.Actions;

/// <summary>
/// Finds <see cref="IActionHandlerProvider"/> implementations in an assembly.
/// Discovery keeps the M1-6 registration seam additive: adding a provider type is enough,
/// the entry point does not change.
/// </summary>
/// <remarks>
/// <para>
/// Isolation is deliberate: a provider whose constructor throws, whose type cannot be
/// instantiated, or whose assembly fails to load is logged and skipped. The remaining
/// providers and the unavailable-action fallback still start, so one broken extension can
/// never take the app down.
/// </para>
/// <para>
/// <b>No default log destination.</b> This type lives in <c>DeviceControl.Core</c> (owner
/// decision 6), which has no tray knowledge. Pass the caller's diagnostics sink — the app
/// passes its tray diagnostics, the service its structured log — or the default no-op
/// discards the messages.
/// </para>
/// </remarks>
public static class HandlerProviderDiscovery
{
    /// <summary>
    /// Instantiates every public, non-abstract provider with a parameterless constructor,
    /// ordered by type name so registration order is deterministic. Failures are reported
    /// through <paramref name="diagnostics"/>, which defaults to a no-op.
    /// </summary>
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
