namespace SenseFace.Services.Push.Records;

public record RawAttLog(string ZkUserId, DateTime PunchTime, int InOutStatus, int VerifyMode);

public record RawUserInfo(string Pin, string Name, int Privilege, string? Password);

public record RawTemplate(string ZkUserId, string SourcePrefix, string TemplateBase64, int TemplateSize);

public record AdmsPushPayload(
    IReadOnlyList<RawAttLog>   AttLogs,
    IReadOnlyList<RawUserInfo> UserInfos,
    IReadOnlyList<RawTemplate> Templates,
    IReadOnlyList<string>      UnknownLines)
{
    public static AdmsPushPayload Empty =>
        new([], [], [], []);

    public bool HasData => AttLogs.Count > 0 || UserInfos.Count > 0 || Templates.Count > 0;
}
