using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using MouseGestureZ.Services;
using Xunit;

namespace MouseGestureZ.Tests;

/// <summary>Window titles and the clipboard are written by strangers: they must never turn into part of a command.</summary>
public class CommandTemplateTests
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private static string[] Split(string arguments)
    {
        IntPtr argv = CommandLineToArgvW("x.exe " + arguments, out int count);
        try { return Enumerable.Range(1, count - 1).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!).ToArray(); }
        finally { LocalFree(argv); }
    }

    private static string Expand(string program, string template, string title, string clip = "CLIP") =>
        CommandTemplate.ExpandArguments(program, template,
            new WindowSnapshot(new IntPtr(7), new IntPtr(7), 9, "mpv.exe", @"C:\Program Files\mpv\mpv.exe", "cls", "cls", title), () => clip);

    [Theory]
    [InlineData("a b", "--name {title} --end")]
    [InlineData("a\" --delete-all \"b", "--name \"{title}\" --end")]
    [InlineData("a\" --delete-all \"b", "--name {title} --end")]
    [InlineData(@"C:\folder with space\", "--name \"{title}\" --end")]
    [InlineData(@"C:\folder with space\", "--name {title} --end")]
    [InlineData(@"C:\plain\", "--name \"{title}\" --end")]
    [InlineData("", "--name {title} --end")]
    [InlineData("a & calc | b % ' ( )", "--name {title} --end")]
    public void NormalPrograms_GetTheUnchangedValueAsOneArgument(string title, string template)
    {
        var args = Split(Expand("tool.exe", template, title));
        Assert.Equal(new[] { "--name", title, "--end" }, args);
    }

    [Fact]
    public void AnyValueInAnyPosition_StaysInsideItsArgument()
    {
        var random = new Random(20261225);
        const string alphabet = "ab \t\"\"\\\\'&%$;-";
        string Next() => string.Concat(Enumerable.Range(0, random.Next(0, 9)).Select(_ => alphabet[random.Next(alphabet.Length)]));
        var templates = new Dictionary<string, Func<string, string, string[]>>
        {
            ["{title}"] = (t, _) => new[] { t },
            ["\"{title}\""] = (t, _) => new[] { t },
            ["-x {title} -y {clipboard} -z"] = (t, c) => new[] { "-x", t, "-y", c, "-z" },
            ["--t={title}"] = (t, _) => new[] { "--t=" + t },
            ["pre{title}post end"] = (t, _) => new[] { "pre" + t + "post", "end" },
            ["{title}{clipboard} end"] = (t, c) => new[] { t + c, "end" },
            ["\"{title}{clipboard}\" end"] = (t, c) => new[] { t + c, "end" },
            ["\"a {title}, b {clipboard}\" end"] = (t, c) => new[] { $"a {t}, b {c}", "end" },
            ["{title}\"q r\" end"] = (t, _) => new[] { t + "q r", "end" },
            ["C:\\d\\{title} end"] = (t, _) => new[] { "C:\\d\\" + t, "end" },
            ["\"C:\\d\\{title}\" end"] = (t, _) => new[] { "C:\\d\\" + t, "end" },
        };
        for (int i = 0; i < 4000; i++)
        {
            string title = Next(), clip = Next();
            foreach (var (template, expected) in templates)
            {
                string line = Expand("tool.exe", template, title, clip);
                var actual = Split(line);
                Assert.True(expected(title, clip).SequenceEqual(actual), $"template <{template}> title <{title}> clip <{clip}> gave <{line}>");
            }
        }
    }

    [Theory]
    [InlineData("explorer.exe", "/select,\"C:\\Program Files\\a.exe\"")]
    [InlineData("tool", "a \"\" b\\\" c ^& %PATH% 'x'  y")]
    [InlineData("cmd.exe", "/c \"echo a & echo \"b c\"\"")]
    public void TemplatesWithoutVariables_AreNotTouched(string program, string template) =>
        Assert.Equal(template, Expand(program, template, "t"));

    [Fact]
    public void TrustedVariables_AreInsertedAsBefore() =>
        Assert.Equal("/select,\"C:\\Program Files\\mpv\\mpv.exe\" 7 mpv.exe", Expand("explorer.exe", "/select,\"{processPath}\" {hwnd} {exe}", "t"));

    [Theory]
    [InlineData("cmd.exe", "/c echo {title} >> log.txt")]
    [InlineData("C:\\Windows\\System32\\cmd", "/c \"echo {title}\"")]
    [InlineData("\"C:\\my tools\\log.bat\"", "\"{title}\"")]
    [InlineData("conhost.exe", "cmd/c echo {title}")]
    public void Cmd_NeverSeesItsOwnSyntaxInAValue(string program, string template)
    {
        string line = Expand(program, template, "x\" & calc | %COMSPEC% ^> !a!\r\ndel \\");
        string value = line.Substring(template.IndexOf('{'), line.Length - template.Length + "{title}".Length);
        Assert.DoesNotContain(value, c => "\"&|%<>^!\r\n".Contains(c));
        Assert.False(value.EndsWith('\\'));
        Assert.Contains("calc", value);
    }

    [Theory]
    [InlineData("-NoProfile -Command \"Add-Content log.txt '{title}'\"")]
    [InlineData("-NoProfile -Command Add-Content log.txt '{title}'")]
    public void PowerShell_SingleQuotedValueIsCompleteAndCannotEndTheString(string template)
    {
        const string title = "it's $(calc) ’; \"calc\" & {x} \\";
        string code = string.Join(" ", Split(Expand("powershell.exe", template, title)).Skip(2));
        Assert.Equal("Add-Content log.txt 'it''s $(calc) ’’; \"calc\" & {x} \\'", code);
    }

    [Theory]
    [InlineData("powershell", "-Command \"Write-Output {title}\"")]
    [InlineData("powershell", "-Command \"Write-Output \\\"don't {title}\\\"\"")]
    [InlineData("pwsh.exe", "\"Write-Output \"\"don't {title}\"\"\"")]
    [InlineData("powershell", "-Command \"& powershell -File x.ps1 {title}\"")]
    [InlineData("powershell", "\"x -File {title}\"")]
    [InlineData("python", "-c \"print('{title}')\"")]
    [InlineData("wsl", "echo {title}")]
    public void ScriptCode_ElsewhereTheValueLosesEverythingThatHasAMeaning(string program, string template)
    {
        string line = Expand(program, template, "[$(calc)`;'\"’“|&{x}\\]");
        Assert.Contains("[calcx]", line);
    }

    [Fact]
    public void PowerShellScriptFile_GetsTheUnchangedValue()
    {
        var args = Split(Expand("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File x.ps1 {title}", "it's $(calc) \"x\""));
        Assert.Equal("it's $(calc) \"x\"", args[^1]);
    }

    [Fact]
    public void ATitleCannotPullInTheClipboard()
    {
        Assert.Equal(new[] { "{clipboard}" }, Split(Expand("tool.exe", "{title}", "{clipboard}", "password")));
        var target = new WindowSnapshot(IntPtr.Zero, IntPtr.Zero, 0, "a.exe", "", "", "", "{clipboard}");
        Assert.Equal("{clipboard}", ActionExecutor.ExpandTemplate("{title}", target, "password"));
    }
}
