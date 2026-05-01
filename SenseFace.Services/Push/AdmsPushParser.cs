using SenseFace.Services.Push.Records;

namespace SenseFace.Services.Push;

/// <summary>
/// Parses the raw body of a ZKTeco ADMS POST to /iclock/cdata.
/// Each line in the body is prefixed with a record type token followed by a tab.
/// Format reference: ZKTeco ADMS Protocol v2.3, Section 4.
/// </summary>
public static class AdmsPushParser
{
    // Known line prefixes from the ADMS spec
    private const string PrefixAttLog  = "ATTLOG";
    private const string PrefixUserInfo = "USERINFO";
    private const string PrefixFace    = "FACE";
    private const string PrefixBioData = "BIODATA";

    public static AdmsPushPayload Parse(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
            return AdmsPushPayload.Empty;

        var attLogs   = new List<RawAttLog>();
        var userInfos = new List<RawUserInfo>();
        var templates = new List<RawTemplate>();
        var unknown   = new List<string>();

        foreach (var line in rawBody.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.TrimEnd('\r');
            var tabIdx  = trimmed.IndexOf('\t');

            string prefix  = tabIdx > 0 ? trimmed[..tabIdx] : trimmed;
            string payload = tabIdx > 0 ? trimmed[(tabIdx + 1)..] : string.Empty;

            switch (prefix)
            {
                case PrefixAttLog:
                    if (TryParseAttLog(payload, out var attLog))
                        attLogs.Add(attLog!);
                    else
                        unknown.Add(trimmed);
                    break;

                case PrefixUserInfo:
                    if (TryParseUserInfo(payload, out var ui))
                        userInfos.Add(ui!);
                    else
                        unknown.Add(trimmed);
                    break;

                case PrefixFace:
                case PrefixBioData:
                    if (TryParseTemplate(prefix, payload, out var tmpl))
                        templates.Add(tmpl!);
                    else
                        unknown.Add(trimmed);
                    break;

                default:
                    unknown.Add(trimmed);
                    break;
            }
        }

        return new AdmsPushPayload(attLogs, userInfos, templates, unknown);
    }

    // ATTLOG line: PIN\tDateTime\tStatus\tVerify\tWorkCode\tReserved
    private static bool TryParseAttLog(string payload, out RawAttLog? result)
    {
        result = null;
        var parts = payload.Split('\t');
        if (parts.Length < 4) return false;

        if (!DateTime.TryParse(parts[1], out var punchTime)) return false;
        if (!int.TryParse(parts[2], out var inOut))          return false;
        if (!int.TryParse(parts[3], out var verify))         return false;

        result = new RawAttLog(parts[0].Trim(), punchTime, inOut, verify);
        return true;
    }

    // USERINFO line: PIN\tName\tPri\tPasswd\tCard\tGrp\tTZ\tVerify\tViceCard
    private static bool TryParseUserInfo(string payload, out RawUserInfo? result)
    {
        result = null;
        var parts = payload.Split('\t');
        if (parts.Length < 2) return false;

        int priv = parts.Length > 2 && int.TryParse(parts[2], out var p) ? p : 0;

        result = new RawUserInfo(
            Pin:      parts[0].Trim(),
            Name:     parts[1].Trim(),
            Privilege: priv,
            Password: parts.Length > 3 ? parts[3].Trim() : null);
        return true;
    }

    // FACE/BIODATA line: PIN\tNo\tIndex\tValid\tDuress\tType\tMajorVer\tMinorVer\tFormat\tTemplate
    private static bool TryParseTemplate(string prefix, string payload, out RawTemplate? result)
    {
        result = null;
        var parts = payload.Split('\t');
        if (parts.Length < 10) return false;

        string zkUserId = parts[0].Trim();
        // Last field is the Base64-encoded template blob
        string templateBase64 = parts[^1].Trim();
        if (string.IsNullOrEmpty(templateBase64)) return false;

        result = new RawTemplate(
            ZkUserId:       zkUserId,
            SourcePrefix:   prefix,
            TemplateBase64: templateBase64,
            TemplateSize:   templateBase64.Length);
        return true;
    }
}
