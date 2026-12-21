using System.Diagnostics;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Emission;

namespace Nopen.Compiler;

// Opt-in observations only. No measured value participates in compilation,
// optimization selection or artifact identity.
internal sealed class CompileMeasurements
{
    private sealed record Stage(string Name, double Milliseconds, long AllocatedBytes);
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly long initialAllocation = GC.GetTotalAllocatedBytes(precise: true);
    private readonly List<Stage> stages = [];
    private long previousTime;
    private long previousAllocation;

    internal CompileMeasurements()
    {
        previousTime = started;
        previousAllocation = initialAllocation;
    }

    private readonly List<Stage> bindingStages = [];
    private long bindingTime;
    private long bindingAllocation;

    // A nested breakdown, included in the integrated-binder total.
    internal void MarkBinding(string name)
    {
        long now = Stopwatch.GetTimestamp();
        long allocation = GC.GetTotalAllocatedBytes(precise: true);
        bindingStages.Add(new(name, Stopwatch.GetElapsedTime(
            bindingStages.Count == 0 ? previousTime : bindingTime, now).TotalMilliseconds,
            Math.Max(0, allocation - (bindingStages.Count == 0 ? previousAllocation : bindingAllocation))));
        bindingTime = now;
        bindingAllocation = allocation;
    }

    internal void Mark(string name)
    {
        long now = Stopwatch.GetTimestamp();
        long allocation = GC.GetTotalAllocatedBytes(precise: true);
        stages.Add(new(name, Stopwatch.GetElapsedTime(previousTime, now).TotalMilliseconds,
            Math.Max(0, allocation - previousAllocation)));
        previousTime = now;
        previousAllocation = allocation;
    }

    private static long? PeakWorkingSet()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            long bytes = process.PeakWorkingSet64;
            return bytes > 0 ? bytes : null;
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or
            System.ComponentModel.Win32Exception or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    internal object Report(V6BindingResult binding, AppIr program, int tokens, long outputBytes, bool optimized, IReadOnlyList<ProviderStep> dependencyPlan)
    {
        long bytes = program.Sources.Sum(s => (long)s.ByteLength);
        double elapsed = Stopwatch.GetElapsedTime(started, previousTime).TotalMilliseconds;
        return new
        {
            languageVersion = "6.0", abi = "1.1 R2", optimized,
            framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            dependencyPlan, sources = program.Sources,
            sourceCount = program.Sources.Count, sourceBytes = bytes, tokens,
            totalMilliseconds = elapsed, allocatedBytes = Math.Max(0, previousAllocation - initialAllocation),
            peakWorkingSetBytes = PeakWorkingSet(),
            bytesPerSecond = elapsed > 0 ? bytes * 1000d / elapsed : (double?)null,
            tokensPerSecond = elapsed > 0 ? tokens * 1000d / elapsed : (double?)null,
            binding.WorkUnits, binding.WorkLimit,
            imports = program.Imports.Count, exports = program.Exports.Count,
            captures = program.Functions.Count(f => f.Parent.HasValue),
            functions = program.Functions.Count,
            instructions = program.Functions.Sum(f => (long)f.Code.Count),
            maxStack = program.Functions.Max(f => f.MaxStack), outputBytes, stages, bindingStages
        };
    }
}
