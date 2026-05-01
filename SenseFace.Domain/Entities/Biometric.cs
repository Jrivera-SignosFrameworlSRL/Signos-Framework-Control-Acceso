namespace SenseFace.Domain.Entities;

public enum BiometricType { Face, Fingerprint, FingerprintDuress }

public class Biometric
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public BiometricType Type { get; set; }

    // Finger index 0-9 (FingerprintOnly); -1 for Face
    public int FingerIndex { get; set; } = -1;

    // Raw template bytes from SDK, stored as Base64 in the DB
    public string TemplateBase64 { get; set; } = string.Empty;
    public int TemplateSize { get; set; }
    public DateTime EnrolledAt { get; set; } = DateTime.UtcNow;
}
