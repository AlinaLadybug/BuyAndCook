using Microsoft.AspNetCore.Components.Server.Circuits;

namespace BuyAndCook.Web.Services;

/// <summary>
/// Cuts a circuit off once its account is no longer valid: nothing the browser sends is handled any more. Asking the
/// browser to reload is not enough, a page can ignore that. Neither is removing the page's components alone: a
/// browser that stops confirming renders stalls the renderer, and they stay.
/// </summary>
public sealed class CircuitRevocation : CircuitHandler
{
    private volatile bool _revoked;

    public void Revoke() => _revoked = true;

    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(Func<CircuitInboundActivityContext, Task> next) =>
        context => _revoked ? Task.CompletedTask : next(context);
}
