namespace TuneForge.Core.Extensions;

/// <summary>A command an add-on adds to the <c>tf-inspect</c> command-line tool.</summary>
public interface ICliCommand
{
    /// <summary>The command word, e.g. "edc16".</summary>
    string Name { get; }

    /// <summary>Usage lines for the help text, already indented like the built-in ones.</summary>
    string Usage { get; }

    /// <summary>Runs the command; the return value is the process exit code (1 = something did not verify).</summary>
    int Run(CliContext context);
}

/// <summary>The command line as <c>tf-inspect</c> parsed it.</summary>
/// <param name="Args">Every argument, the command word first.</param>
/// <param name="Path">The first argument after the command word.</param>
/// <param name="Rest">Further positional arguments.</param>
/// <param name="Limit">--limit, default 10.</param>
public sealed record CliContext(string[] Args, string Path, IReadOnlyList<string> Rest, int Limit)
{
    /// <summary>The value after an option, e.g. Value("--out").</summary>
    public string? Value(string name) => Args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();

    public bool Has(string flag) => Args.Contains(flag);
}
