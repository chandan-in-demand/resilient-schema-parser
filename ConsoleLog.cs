namespace ResilientSchemaParser;

/// <summary>
/// Stands in for the pipeline's logger (an ILogger in a real service). Writes one coloured entry per
/// call; continuation lines are indented under the level tag so a multi-line warning reads as one entry.
/// </summary>
public sealed class ConsoleLog
{
    private const string Indent = "        ";

    public void Info(string text) => Write("INFO", text, ConsoleColor.Gray);

    public void Warning(string text) => Write("WARN", text, ConsoleColor.Yellow);

    public void Error(string text) => Write("ERROR", text, ConsoleColor.Red);

    private static void Write(string level, string text, ConsoleColor color)
    {
        Console.ForegroundColor = color;
        Console.WriteLine($"[{level,-5}] {text.ReplaceLineEndings(Environment.NewLine + Indent)}");
        Console.ResetColor();
    }
}
