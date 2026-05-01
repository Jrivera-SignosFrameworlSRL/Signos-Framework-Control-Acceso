using Microsoft.AspNetCore.SignalR;
using SenseFace.Domain.Interfaces;
using SenseFace.Web.Hubs;

namespace SenseFace.Web.Notifications;

/// <summary>
/// Publica eventos ADMS (request/response del dispositivo) a la consola web vía SignalR.
/// </summary>
public sealed class AdmsEventBus(IHubContext<AttendanceHub> hub) : IAdmsEventBus
{
    public Task PublishAsync(string direction, string sn, string label, string detail,
        CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("AdmsLog", new
        {
            ts        = DateTime.Now.ToString("HH:mm:ss.fff"),
            direction,
            sn        = string.IsNullOrEmpty(sn) ? "—" : sn,
            label,
            detail
        }, ct);
}
