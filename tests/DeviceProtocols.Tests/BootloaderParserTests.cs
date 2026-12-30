using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;

namespace DeviceProtocols.Tests;

/// <summary>The bootloader and command line parsers, and telling the modes apart.</summary>
public class BootloaderParserTests
{
    private const string Menu = "\r\nGecko Bootloader v2.05.01\r\n1. upload gbl\r\n2. run\r\n3. ebl info\r\nBL > \0";

    private static byte[] Ascii(string s) => Encoding.Latin1.GetBytes(s);

    private static List<BootloaderChunk> Parse(params string[] reads)
    {
        var parser = new BootloaderParser();
        return [.. reads.SelectMany(r => parser.Push(Ascii(r)))];
    }

    [Fact]
    public void Menu_has_version_and_options()
    {
        var menu = Assert.IsType<BootloaderMenuChunk>(Assert.Single(Parse(Menu)));
        Assert.Equal("2.05.01", menu.Version);
        Assert.Equal([new(1, "upload gbl"), new(2, "run"), new(3, "ebl info")], menu.Options);
    }

    [Fact]
    public void Menu_split_over_reads_is_one_menu()
    {
        Assert.IsType<BootloaderMenuChunk>(Assert.Single(Parse([.. Menu.Select(c => c.ToString())])));
    }

    [Fact]
    public void Menu_after_a_misplaced_NUL_or_leftovers_is_found()
    {
        var chunks = Parse("\0\r\nnoise\r\n" + Menu.TrimStart());
        Assert.Equal("2.05.01", Assert.IsType<BootloaderMenuChunk>(Assert.Single(chunks)).Version);
    }

    [Fact]
    public void Menu_without_version_is_an_error() =>
        Assert.IsType<BootloaderErrorChunk>(Assert.Single(Parse("Gecko Bootloader\r\n1. run\r\nBL >\0")));

    [Fact]
    public void Control_bytes_and_text_are_told_apart()
    {
        Assert.Equal(
            [new BootloaderMessageChunk("begin upload"), new BootloaderFlowChunk(XModemByte.C), new BootloaderFlowChunk(XModemByte.Ack),
             new BootloaderFlowChunk(XModemByte.Nak), new BootloaderFlowChunk(XModemByte.Can)],
            Parse("\r\nbegin upload\r\n\0", "C", "\x06\x15\x18"));
    }

    [Theory]
    [InlineData("file error 0x\044\r\n")]
    [InlineData("file error 0x44\0\r\n")]
    [InlineData("file error 0x\0", "44\r\n")]
    [InlineData("file error 0x\04", "4\r\n")]
    [InlineData("file err", "or 0x\044\r\n")]
    public void Error_code_after_the_NUL_belongs_to_the_message(params string[] reads) =>
        Assert.Equal(new BootloaderMessageChunk("file error 0x44"), Assert.Single(Parse(reads)));

    [Fact]
    public void Text_without_NUL_waits_for_the_flush()
    {
        var parser = new BootloaderParser();
        Assert.Empty(parser.Push(Ascii(Menu.TrimEnd('\0'))));
        Assert.True(parser.HasPartialOutput);
        Assert.IsType<BootloaderMenuChunk>(Assert.Single(parser.Flush()));
        Assert.False(parser.HasPartialOutput);
    }

    [Theory]
    [InlineData(SerialMode.SerialApi, "\x06")]
    [InlineData(SerialMode.SerialApi, "\x01\x03\x00\x0A\xF6")]
    [InlineData(SerialMode.Bootloader, "\0\r\nGeck")]
    [InlineData(SerialMode.Bootloader, "\r", "\nGecko Bootloader")]
    [InlineData(SerialMode.Bootloader, "\x18\x18\x18", "\r\nSerial upload aborted\r\n\0")]
    [InlineData(SerialMode.Cli, "\r\n> ")]
    [InlineData(SerialMode.Cli, "\r", "\n> ")]
    [InlineData(SerialMode.Cli, "\x15", "some text")]
    [InlineData(SerialMode.SerialApi, "\x15", "\x01\x03")]
    [InlineData(SerialMode.Unknown, "\x15")]
    [InlineData(SerialMode.Unknown, "\r\n\0")]
    public void Mode_is_detected(object expected, params string[] reads)
    {
        var detector = new SerialModeDetector();
        var mode = SerialMode.Unknown;
        foreach (var read in reads) mode = detector.Inspect(Ascii(read)).Mode;
        Assert.Equal((SerialMode)expected, mode);
    }

    [Fact]
    public void Held_back_line_breaks_are_passed_on_with_the_next_chunk()
    {
        var detector = new SerialModeDetector();
        Assert.True(detector.Inspect(Ascii("\r")).Data.IsEmpty);
        Assert.Equal(Ascii("\r\nGecko"), detector.Inspect(Ascii("\nGecko")).Data.ToArray());
    }

    // zwave-js CLIParser.test.ts
    [Fact]
    public void Command_line_argument_placeholders_are_not_the_prompt()
    {
        var parser = new CliParser();
        Assert.Empty(parser.Push(Ascii("help\r\nset_region                    Set the configured region\r\n                              [string] <region>\r\nset_powerlevel                Set the configured RF power values\r\n                              [int16] <iTxPowerLevelMax> <iTxPowe")));
        var chunks = parser.Push(Ascii("rLevelAdjust> <iTxPowerLevelMaxLR>\r\nbootloader                    Restart into bootloader\r\n> "));

        Assert.Equal(2, chunks.Count);
        var text = Assert.IsType<CliMessageChunk>(chunks[0]).Text;
        Assert.Contains("[int16] <iTxPowerLevelMax> <iTxPowerLevelAdjust> <iTxPowerLevelMaxLR>", text, StringComparison.Ordinal);
        Assert.IsType<CliPromptChunk>(chunks[1]);
        var commands = EndDeviceCli.ParseCommands(text);
        Assert.Equal("Restart into bootloader", commands["bootloader"]);
        Assert.Equal("Set the configured region [string] <region>", commands["set_region"]);
    }

    [Fact]
    public void Command_line_log_lines_need_no_prompt() =>
        Assert.IsType<CliMessageChunk>(Assert.Single(new CliParser().Push(Ascii("[I] something happened\r\n"))));

    [Fact]
    public void Bootloader_errors_are_explained_by_kind()
    {
        Assert.Contains("rejected the image", GeckoBootloader.ExplainError(true, 0x18), StringComparison.Ordinal);
        Assert.Contains("transfer was canceled", GeckoBootloader.ExplainError(false, 0x18), StringComparison.Ordinal);
        Assert.Null(GeckoBootloader.ExplainError(true, 0x99));
    }
}
