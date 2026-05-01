namespace SenseFace.Domain.DTOs;

public record DeviceDto(int Id, string Name, string IpAddress, int Port, string SerialNumber, bool IsActive);

public record CreateDeviceRequest(string Name, string IpAddress, int Port, string SerialNumber);
