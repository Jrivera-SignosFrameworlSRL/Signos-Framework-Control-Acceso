namespace SenseFace.Domain.Entities;

public enum CommandStatus { Pending = 0, Sent = 1, Acknowledged = 2, Failed = 3 }

public class DeviceCommandQueue
{
    public int Id { get; set; }

    // Identificador secuencial que el dispositivo usa para confirmar recepción
    public int CommandId { get; set; }
    public string DeviceSerial { get; set; } = string.Empty;
    public string CommandType { get; set; } = string.Empty;

    // Payload completo incluyendo el prefijo "C:{CommandId}:..."
    public string Payload { get; set; } = string.Empty;
    public CommandStatus Status { get; set; } = CommandStatus.Pending;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
}
