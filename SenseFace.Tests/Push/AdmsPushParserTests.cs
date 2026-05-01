using FluentAssertions;
using SenseFace.Services.Push;
using Xunit;

namespace SenseFace.Tests.Push;

public class AdmsPushParserTests
{
    // --- Valid ATTLOG scenarios ---

    [Fact]
    public void Parse_ValidAttLog_ReturnsOneRecord()
    {
        const string body = "ATTLOG\t001\t2024-01-15 08:00:00\t0\t15\t0\t0\n";

        var payload = AdmsPushParser.Parse(body);

        payload.AttLogs.Should().HaveCount(1);
        var log = payload.AttLogs[0];
        log.ZkUserId.Should().Be("001");
        log.PunchTime.Should().Be(new DateTime(2024, 1, 15, 8, 0, 0));
        log.InOutStatus.Should().Be(0);
        log.VerifyMode.Should().Be(15); // 15 = Face recognition
    }

    [Fact]
    public void Parse_MultipleAttLogs_ReturnsAll()
    {
        const string body =
            "ATTLOG\t001\t2024-01-15 08:00:00\t0\t15\t0\t0\n" +
            "ATTLOG\t002\t2024-01-15 08:05:30\t0\t1\t0\t0\n"  +
            "ATTLOG\t003\t2024-01-15 08:10:00\t1\t15\t0\t0\n";

        var payload = AdmsPushParser.Parse(body);

        payload.AttLogs.Should().HaveCount(3);
    }

    [Fact]
    public void Parse_AttLogWithMixedLineEndings_Parses()
    {
        // Devices may send CRLF
        const string body = "ATTLOG\t001\t2024-01-15 08:00:00\t0\t15\t0\t0\r\n";

        var payload = AdmsPushParser.Parse(body);

        payload.AttLogs.Should().HaveCount(1);
    }

    // --- Malformed ATTLOG scenarios ---

    [Fact]
    public void Parse_AttLogMissingFields_SkipsRecord()
    {
        // Only 2 tab-separated fields — too few to parse
        const string body = "ATTLOG\t001\t2024-01-15 08:00:00\n";

        var payload = AdmsPushParser.Parse(body);

        payload.AttLogs.Should().BeEmpty();
        payload.UnknownLines.Should().HaveCount(1);
    }

    [Fact]
    public void Parse_AttLogInvalidDate_SkipsRecord()
    {
        const string body = "ATTLOG\t001\tNOT_A_DATE\t0\t15\t0\t0\n";

        var payload = AdmsPushParser.Parse(body);

        payload.AttLogs.Should().BeEmpty();
        payload.UnknownLines.Should().HaveCount(1);
    }

    [Fact]
    public void Parse_AttLogNonNumericStatus_SkipsRecord()
    {
        const string body = "ATTLOG\t001\t2024-01-15 08:00:00\tXXX\t15\t0\t0\n";

        var payload = AdmsPushParser.Parse(body);

        payload.AttLogs.Should().BeEmpty();
    }

    // --- USERINFO scenarios ---

    [Fact]
    public void Parse_ValidUserInfo_ReturnsRecord()
    {
        const string body = "USERINFO\t001\tJohn Doe\t0\t\t0\t0\t0\t\n";

        var payload = AdmsPushParser.Parse(body);

        payload.UserInfos.Should().HaveCount(1);
        payload.UserInfos[0].Pin.Should().Be("001");
        payload.UserInfos[0].Name.Should().Be("John Doe");
        payload.UserInfos[0].Privilege.Should().Be(0);
    }

    [Fact]
    public void Parse_UserInfoMinimalFields_Parses()
    {
        const string body = "USERINFO\t042\tJane\n";

        var payload = AdmsPushParser.Parse(body);

        payload.UserInfos.Should().HaveCount(1);
        payload.UserInfos[0].Pin.Should().Be("042");
    }

    // --- Template scenarios ---

    [Fact]
    public void Parse_FaceTemplate_ReturnsTemplate()
    {
        string fakeBase64 = Convert.ToBase64String(new byte[100]);
        string body = $"FACE\t001\t0\t50\t1\t0\t50\t1\t1\t3\t{fakeBase64}\n";

        var payload = AdmsPushParser.Parse(body);

        payload.Templates.Should().HaveCount(1);
        payload.Templates[0].SourcePrefix.Should().Be("FACE");
        payload.Templates[0].ZkUserId.Should().Be("001");
        payload.Templates[0].TemplateBase64.Should().Be(fakeBase64);
    }

    [Fact]
    public void Parse_FaceTemplateWithEmptyBlob_SkipsRecord()
    {
        const string body = "FACE\t001\t0\t50\t1\t0\t50\t1\t1\t3\t\n";

        var payload = AdmsPushParser.Parse(body);

        payload.Templates.Should().BeEmpty();
    }

    // --- Edge cases ---

    [Fact]
    public void Parse_EmptyBody_ReturnsEmptyPayload()
    {
        var payload = AdmsPushParser.Parse(string.Empty);

        payload.HasData.Should().BeFalse();
    }

    [Fact]
    public void Parse_NullBody_ReturnsEmptyPayload()
    {
        var payload = AdmsPushParser.Parse(null!);

        payload.HasData.Should().BeFalse();
    }

    [Fact]
    public void Parse_UnknownPrefix_LandsInUnknownLines()
    {
        const string body = "OPLOG\tsome_oplog_data\n";

        var payload = AdmsPushParser.Parse(body);

        payload.UnknownLines.Should().HaveCount(1);
        payload.AttLogs.Should().BeEmpty();
    }

    [Fact]
    public void Parse_MixedValidAndInvalidLines_OnlyParsesValid()
    {
        const string body =
            "ATTLOG\t001\t2024-01-15 08:00:00\t0\t15\t0\t0\n" +
            "ATTLOG\tBAD_LINE\n" +
            "USERINFO\t002\tAlice\n";

        var payload = AdmsPushParser.Parse(body);

        payload.AttLogs.Should().HaveCount(1);
        payload.UserInfos.Should().HaveCount(1);
        payload.UnknownLines.Should().HaveCount(1);
    }

    // --- Connection timeout scenario (verifies no hang) ---

    [Fact]
    public void Parse_LargeBodyWith1000AttLogs_CompletesWithin1Second()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 1000; i++)
            sb.AppendLine($"ATTLOG\t{i:D4}\t2024-01-15 08:00:00\t0\t15\t0\t0");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var payload = AdmsPushParser.Parse(sb.ToString());
        sw.Stop();

        payload.AttLogs.Should().HaveCount(1000);
        sw.ElapsedMilliseconds.Should().BeLessThan(1000);
    }
}
