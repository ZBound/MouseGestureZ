using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MouseGestureZ.Services;

/// <summary>
/// Fills {title}, {clipboard} and the like into user-written templates. A window title or the clipboard can be set by any
/// web page, and commands may run elevated, so on a command line such a value must stay what it is: the content of one
/// argument, never syntax. The template itself is passed on exactly as the user wrote it.
/// </summary>
public static class CommandTemplate
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex Variable = new(@"\{(exe|title|hwnd|class|processPath|clipboard)\}", Options);
    private static readonly Regex UsesCmd = new(@"(?:^|[\s""'\\/])cmd(?:\.exe)?(?=$|[\s""'/])|\.(?:bat|cmd)(?=$|[\s""'])", Options);
    private static readonly Regex UsesPowerShell = new(@"(?:^|[\s""'\\/])(?:powershell|pwsh)(?:\.exe)?(?=$|[\s""'])", Options);
    private static readonly Regex PowerShellRunsFile = new(@"^\s*(?:-\w+(?:\s+[^-\s""']\S*)?\s+)*-File\s", Options);
    private static readonly Regex PowerShellRunsCode = new(@"(?:^|[\s""'])-(?:c|co|com|comm|comma|comman|command)\s", Options);
    private static readonly Regex UsesOtherInterpreter = new(@"(?:^|[\s""'\\/])(?:bash|sh|zsh|python|pythonw|py|node|perl|ruby|php|mshta)(?:\.exe)?(?=$|[\s""'])", Options);
    private static readonly Regex OtherRunsCode = new(@"(?:^|[\s""'])(?:-[a-z]{0,2}[cerp]|--eval|--print)\s|(?:java|vb)script:", Options);
    private static readonly Regex UsesWsl = new(@"(?:^|[\s""'\\/])wsl(?:\.exe)?(?=$|[\s""'])", Options); // always goes through a Linux shell

    private const string CmdSyntax = "\"%!&|<>^";
    private const string ScriptSyntax = "\"'`$;&|<>(){}\\";
    private const string SingleQuotes = "'\u2018\u2019\u201A\u201B"; // PowerShell treats typographic quotes like plain ones
    private const string DoubleQuotes = "\u201C\u201D\u201E";

    /// <summary>Returns true if the template references untrusted external input ({title}, {clipboard}, {class}).</summary>
    public static bool ContainsUntrustedVariable(string template)
    {
        if (string.IsNullOrEmpty(template)) return false;
        foreach (Match m in Variable.Matches(template))
        {
            if (ComesFromOutside(m.Groups[1].Value)) return true;
        }
        return false;
    }

    /// <summary>For text that is only shown or opened as a whole. Values are inserted as they are and never expanded again.</summary>
    public static string ExpandText(string template, WindowSnapshot target, Func<string> clipboard) =>
        string.IsNullOrEmpty(template)
            ? string.Empty
            : Variable.Replace(template, m => ValueOf(m.Groups[1].Value, target, clipboard));

    /// <summary>For the arguments of <paramref name="program"/>.</summary>
    public static string ExpandArguments(string program, string template, WindowSnapshot target, Func<string> clipboard)
    {
        if (string.IsNullOrEmpty(template)) return string.Empty;

        string whole = program.Trim().Trim('"') + " " + template;
        bool cmd = UsesCmd.IsMatch(whole) || StartsBatchFile(program);
        bool powerShell = UsesPowerShell.IsMatch(whole) && (!PowerShellRunsFile.IsMatch(template) || PowerShellRunsCode.IsMatch(template));
        bool other = UsesWsl.IsMatch(whole) || (UsesOtherInterpreter.IsMatch(whole) && OtherRunsCode.IsMatch(template));

        var line = new ArgumentWriter();
        int pos = 0;
        foreach (Match m in Variable.Matches(template))
        {
            line.AppendTemplate(template.AsSpan(pos, m.Index - pos));
            pos = m.Index + m.Length;

            string name = m.Groups[1].Value;
            string value = ValueOf(name, target, clipboard).Replace("\0", string.Empty);
            if (!ComesFromOutside(name))
                line.AppendTemplate(value);
            else if (cmd) // cmd has no reliable way to quote these characters, so they are dropped
                line.AppendTemplate(Without(value, powerShell || other ? CmdSyntax + ScriptSyntax + SingleQuotes + DoubleQuotes : CmdSyntax).TrimEnd('\\'));
            else if (powerShell && !other && IsInsideSingleQuotes(template.AsSpan(0, m.Index)))
                line.AppendValue(string.Concat(value.Select(c => SingleQuotes.Contains(c) ? new string(c, 2) : c.ToString())));
            else if (powerShell || other)
                line.AppendValue(Without(value, ScriptSyntax + SingleQuotes + DoubleQuotes));
            else
                line.AppendValue(value);
        }
        line.AppendTemplate(template.AsSpan(pos));
        return line.Finish();
    }

    private static string ValueOf(string name, WindowSnapshot target, Func<string> clipboard) => name.ToLowerInvariant() switch
    {
        "exe" => target.ProcessName,
        "title" => target.Title,
        "hwnd" => target.Hwnd.ToInt64().ToString(),
        "class" => target.ClassName,
        "processpath" => target.ProcessPath,
        _ => clipboard()
    } ?? string.Empty;

    private static bool ComesFromOutside(string name) => name.ToLowerInvariant() is "title" or "clipboard" or "class";

    private static string Without(string value, string syntax) =>
        string.Concat(value.Where(c => !syntax.Contains(c)).Select(c => char.IsControl(c) ? ' ' : c));

    /// <summary>Only says yes when it is certain: an apostrophe inside a double-quoted string does not open anything.</summary>
    private static bool IsInsideSingleQuotes(ReadOnlySpan<char> before)
    {
        if (before.IndexOfAny('`', '#') >= 0 || before.IndexOfAny(DoubleQuotes) >= 0
            || before.Contains("\\\"", StringComparison.Ordinal) || before.Contains("\"\"", StringComparison.Ordinal)) return false;
        bool inside = false;
        foreach (char c in before)
            if (SingleQuotes.Contains(c)) inside = !inside;
        return inside;
    }

    /// <summary>"code" or "npm" without an extension are batch files on most machines, and cmd parses their arguments again.</summary>
    private static bool StartsBatchFile(string program)
    {
        try
        {
            string name = program.Trim().Trim('"');
            if (name.Length == 0 || Path.HasExtension(name)) return false;
            var folders = Path.GetDirectoryName(name) is { Length: > 0 }
                ? new[] { string.Empty }
                : (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);
            foreach (string folder in folders)
            {
                string path = Path.Combine(folder.Trim().Trim('"'), name);
                if (File.Exists(path + ".com") || File.Exists(path + ".exe")) return false;
                if (File.Exists(path + ".bat") || File.Exists(path + ".cmd")) return true;
            }
        }
        catch (ArgumentException) { } // characters that cannot be in a path
        return false;
    }

    /// <summary>
    /// Follows the quoting rules every normal Windows program uses to split its command line (CommandLineToArgvW), so that
    /// an inserted value always ends up inside a single argument.
    /// </summary>
    private sealed class ArgumentWriter
    {
        private readonly StringBuilder _line = new();
        private bool _quoted;     // inside quotes from the template
        private bool _ownQuotes;  // inside quotes added around a value
        private bool _valueEndsHere;

        public void AppendTemplate(ReadOnlySpan<char> text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (_ownQuotes)
                {
                    if (c == '"')
                    {
                        // "a b" directly followed by "c d" would read as an escaped quote: let one pair cover both
                        _ownQuotes = false;
                        _quoted = true;
                        continue;
                    }
                    CloseOwnQuotes();
                }

                if (c == '"' && _valueEndsHere) DoubleTrailingBackslashes();
                _valueEndsHere = false;
                if (c == '"' && TrailingBackslashes() % 2 == 0)
                {
                    if (_quoted && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        _line.Append("\"\"");
                        i++;
                        continue;
                    }
                    _quoted = !_quoted;
                }
                _line.Append(c);
            }
        }

        public void AppendValue(string value)
        {
            if (!_quoted && !_ownQuotes && (value.Length == 0 || value.Any(c => char.IsWhiteSpace(c) || c == '"')))
            {
                DoubleTrailingBackslashes();
                _line.Append('"');
                _ownQuotes = true;
            }
            foreach (char c in value)
            {
                if (c == '"')
                {
                    DoubleTrailingBackslashes();
                    _line.Append('\\');
                }
                _line.Append(c);
            }
            _valueEndsHere = true;
        }

        public string Finish()
        {
            if (_ownQuotes) CloseOwnQuotes();
            return _line.ToString();
        }

        private void CloseOwnQuotes()
        {
            DoubleTrailingBackslashes();
            _line.Append('"');
            _ownQuotes = false;
            _valueEndsHere = false;
        }

        private int TrailingBackslashes()
        {
            int n = 0;
            while (n < _line.Length && _line[_line.Length - 1 - n] == '\\') n++;
            return n;
        }

        private void DoubleTrailingBackslashes() => _line.Append('\\', TrailingBackslashes());
    }
}
