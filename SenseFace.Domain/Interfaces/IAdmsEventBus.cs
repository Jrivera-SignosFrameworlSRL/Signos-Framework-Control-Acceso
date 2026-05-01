namespace SenseFace.Domain.Interfaces;

/// <summary>
/// Bus de eventos para la consola ADMS.
/// Implementado en SenseFace.Web vía SignalR para evitar dependencia circular.
/// direction: "IN" = dispositivo → servidor, "OUT" = servidor → dispositivo.
/// </summary>
public interface IAdmsEventBus
{
    Task PublishAsync(string direction, string sn, string label, string detail,
        CancellationToken ct = default);
}
