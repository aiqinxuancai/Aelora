/// <summary>
/// Runs the core tests without a test framework. A failing test is reported with its exception and the rest still run;
/// the exit code is 1 when any failed. Arguments select tests whose name contains one of them (case-insensitive), e.g.
/// <c>dotnet run --project tests/Aelora.Tests -- "Mikan" "review"</c>. Tests in a file share its setup and may depend
/// on earlier ones, so a selected test can fail where the full run passes.
/// </summary>
static class TestRunner
{
    private static readonly List<(string Name, Exception Error)> failures = [];
    private static string[] filters = [];
    private static int passed, unselected;

    public static void Configure(string[] args) => filters = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();

    private static bool Selected(string name)
    {
        if (filters.Length == 0 || filters.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase))) return true;
        unselected++;
        return false;
    }

    public static void Test(string name, Action action)
    {
        if (!Selected(name)) return;
        try { action(); Pass(name); }
        catch (Exception ex) { Fail(name, ex); }
    }

    public static async Task TestAsync(string name, Func<Task> action)
    {
        if (!Selected(name)) return;
        try { await action(); Pass(name); }
        catch (Exception ex) { Fail(name, ex); }
    }

    private static void Pass(string name)
    {
        passed++;
        Console.WriteLine("PASS " + name);
    }

    private static void Fail(string name, Exception error)
    {
        failures.Add((name, error));
        Console.WriteLine("FAIL " + name);
        Console.WriteLine("     " + error.ToString().Replace("\n", "\n     "));
    }

    /// <summary>Prints the totals and the failed tests; returns the process exit code.</summary>
    public static int Summary()
    {
        Console.WriteLine();
        if (failures.Count > 0)
        {
            Console.WriteLine($"{failures.Count} test(s) failed:");
            foreach (var (name, error) in failures) Console.WriteLine($"  {name}: {error.GetType().Name}: {error.Message}");
        }
        Console.WriteLine($"{passed} tests passed, {failures.Count} failed" + (unselected > 0 ? $", {unselected} not selected." : "."));
        return failures.Count == 0 ? 0 : 1;
    }
}
