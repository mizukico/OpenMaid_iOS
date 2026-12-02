using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace SpikeCore;

/// <summary>
/// What the runtime reports about itself: architecture, runtime identifier, .NET version, and
/// whether this build may generate code at run time. On an iOS device the last one is the answer
/// the whole Phase 1 gate turns on.
/// </summary>
public static class EnvironmentProbe
{
    public static IReadOnlyList<ProbeResult> Run()
    {
        var results = new List<ProbeResult>();

        results.Add(Probes.Timed("environment.runtime", () =>
        {
            var parts = new[]
            {
                $"framework={RuntimeInformation.FrameworkDescription}",
                $"rid={RuntimeInformation.RuntimeIdentifier}",
                $"processArch={RuntimeInformation.ProcessArchitecture}",
                $"osArch={RuntimeInformation.OSArchitecture}",
                $"os={RuntimeInformation.OSDescription}",
                $"clr={Environment.Version}",
                $"cpus={Environment.ProcessorCount}",
                $"baseDir={AppContext.BaseDirectory}",
            };
            return string.Join("; ", parts);
        }));

        results.Add(ProbeFor("environment.aot", () =>
        {
            // The two flags that decide whether reflection-based code generation can work at all.
            var dynamicCode = RuntimeFeature.IsDynamicCodeSupported;
            var dynamicCompiled = RuntimeFeature.IsDynamicCodeCompiled;
            return (true, $"IsDynamicCodeSupported={dynamicCode}; IsDynamicCodeCompiled={dynamicCompiled}");
        }));

        results.Add(ProbeFor("environment.dynamic-assembly", () =>
        {
            // Diagnostic on purpose: a JIT answers with a real assembly, an AOT runtime refuses.
            // Either answer is information for the port, so this probe never fails the run.
            try
            {
#pragma warning disable IL3050, IL2026 // Probing the unsupported path is the point of this probe.
                var name = new System.Reflection.AssemblyName("Spike.DynamicProbe");
                var assembly = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(
                    name, System.Reflection.Emit.AssemblyBuilderAccess.Run);
                return (true, $"supported: {assembly.FullName}");
#pragma warning restore IL3050, IL2026
            }
            catch (Exception ex)
            {
                return (true, $"unsupported: {ex.GetType().Name}: {ex.Message}");
            }
        }, diagnostic: true));

        return results;
    }

    private static ProbeResult ProbeFor(string name, Func<(bool, string)> body, bool diagnostic = false)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var (ok, detail) = body();
            watch.Stop();
            return new ProbeResult
            {
                Name = name,
                Ok = diagnostic || ok,
                Diagnostic = diagnostic,
                Detail = detail,
                ElapsedMs = watch.ElapsedMilliseconds,
            };
        }
        catch (Exception ex)
        {
            watch.Stop();
            return new ProbeResult
            {
                Name = name,
                Ok = diagnostic,
                Diagnostic = diagnostic,
                Detail = $"EXCEPTION {ex.GetType().Name}: {ex.Message}",
                ElapsedMs = watch.ElapsedMilliseconds,
            };
        }
    }
}
