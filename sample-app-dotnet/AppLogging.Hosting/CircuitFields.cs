using System.Diagnostics;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;

namespace AppLogging.Hosting;

/// <summary>
/// The page and the user of one Blazor circuit. What a user does there comes in over a connection that stays
/// open, so the request that HttpContext then gives is not about the page.
/// </summary>
/// <remarks>
/// Takes the provider, not the services it needs: those are missing in an application without Blazor, where the
/// container would refuse this class when it checks the registrations.
/// </remarks>
internal sealed class CircuitFields(IServiceProvider services) : CircuitHandler
{
    /// <summary>The circuit whose work is running, also after an await; null outside a circuit.</summary>
    public static readonly AsyncLocal<CircuitFields?> Current = new();

    /// <summary>
    /// The activity of the page event being handled, for example a click. Still there after Blazor has ended it,
    /// which it does before it reports the event's exception.
    /// </summary>
    public static readonly AsyncLocal<Activity?> Event = new();

    private static readonly object ClosingKey = new();

    private Task<AuthenticationState>? latest;

    // Outside the application's own handlers, so that their logs have the fields too
    public override int Order => int.MinValue;

    /// <summary>Without the query string, which can hold personal data.</summary>
    public string? Path
    {
        get
        {
            try
            {
                return services.GetService<NavigationManager>() is { } navigation
                    ? PathString.FromUriComponent(new Uri(navigation.Uri)).Value
                    : null;
            }
            catch (Exception)
            {
                return null; // no page yet, or the circuit is gone; a log must never fail for that
            }
        }
    }

    public string? UserId { get; private set; }

    public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        try
        {
            if (services.GetService<AuthenticationStateProvider>() is { } provider)
            {
                provider.AuthenticationStateChanged += Follow;
                Follow(provider.GetAuthenticationStateAsync());
            }
        }
        catch (Exception)
        {
            // Authentication is not set up: the logs have no user then
        }
        return Task.CompletedTask;
    }

    // The components are disposed after this, outside any inbound activity. The request that closes the circuit is
    // the one thing that their logs can still see.
    public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        if (services.GetService<IHttpContextAccessor>()?.HttpContext is { } context)
        {
            context.Items[ClosingKey] = this;
        }
        return Task.CompletedTask;
    }

    /// <summary>The circuit that this request is closing, if any.</summary>
    public static CircuitFields? ClosingIn(HttpContext context) =>
        context.Items.TryGetValue(ClosingKey, out var circuit) ? (CircuitFields?)circuit : null;

    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(
        Func<CircuitInboundActivityContext, Task> next) => async context =>
    {
        // Ends with this method, as every change an async method makes to an AsyncLocal does. Event handlers that
        // go on after it have their own copy.
        Current.Value = this;
        await next(context);
    };

    // Not awaited by the circuit: a slow provider must not hold up the page
    private async void Follow(Task<AuthenticationState> state)
    {
        latest = state;
        string? user = null;
        try
        {
            if ((await state).User.Identity is { IsAuthenticated: true, Name: { } name })
            {
                user = name;
            }
        }
        catch (Exception)
        {
            // Failed to find out who it is: not known then
        }
        if (latest == state) // not overtaken by a later change
        {
            UserId = user;
        }
    }
}

/// <summary>Notes the activity of each page event in <see cref="CircuitFields.Event"/>.</summary>
internal sealed class CircuitEventProcessor : BaseProcessor<Activity>
{
    // Called by Blazor's own code just before the event handler, so the value reaches all that follows from the
    // event, and nothing else
    public override void OnStart(Activity activity)
    {
        if (activity.OperationName == "Microsoft.AspNetCore.Components.HandleEvent")
        {
            CircuitFields.Event.Value = activity;
        }
    }
}
