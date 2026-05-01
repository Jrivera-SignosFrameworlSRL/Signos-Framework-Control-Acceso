namespace SenseFace.Domain.DTOs;

public record BiometricTemplateDto(
    int EmployeeId,
    string ZkUserId,
    string Type,           // "Face" | "Fingerprint"
    int FingerIndex,
    string TemplateBase64,
    int TemplateSize);

public record EnrollResultDto(
    int UsersDownloaded,
    int TemplatesDownloaded,
    IReadOnlyList<string> Errors);

public record ReplicateResultDto(
    int DevicesSucceeded,
    int DevicesFailed,
    IReadOnlyList<string> Errors);
