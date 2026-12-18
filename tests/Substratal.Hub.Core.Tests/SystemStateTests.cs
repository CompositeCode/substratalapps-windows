using System.Net;
using Substratal.Hub.Core.Api;
using Substratal.Hub.Core.Auth;
using Substratal.Hub.Core.Navigation;
using Substratal.Hub.Core.ViewModels;
using Xunit;

namespace Substratal.Hub.Core.Tests;

public class SystemStateTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    static (HttpClient Client, SystemStatus Status, ManualClock Clock) Make(params Func<HttpRequestMessage, HttpResponseMessage>[] responses)
    {
        var clock = new ManualClock(Now);
        var status = new SystemStatus(clock);
        var client = new HttpClient(new SystemStateHandler(status) { InnerHandler = new StubHandler(responses) }) { BaseAddress = ApiEnvironment.Production.BaseUrl };
        return (client, status, clock);
    }

    static HttpResponseMessage Unavailable(string? reason, int retryAfterSeconds)
    {
        var details = reason is null ? "" : $$""","details":{"reason":"{{reason}}"}""";
        var r = StubHandler.Json(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"code\":\"service_unavailable\",\"message\":\"Down.\"" + details + "}}");
        r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfterSeconds));
        return r;
    }

    [Fact]
    public async Task A_network_failure_marks_the_app_offline_and_the_next_response_clears_it()
    {
        var (client, status, _) = Make(_ => throw new HttpRequestException("no route"), _ => StubHandler.Json(HttpStatusCode.OK, "{}"));

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("users/me", TestContext.Current.CancellationToken));
        Assert.True(status.Offline);
        Assert.False(status.CanWrite);

        await client.GetAsync("users/me", TestContext.Current.CancellationToken);
        Assert.False(status.Offline);
    }

    [Fact]
    public async Task A_503_sets_a_retry_time_from_retry_after()
    {
        var (client, status, _) = Make(_ => Unavailable(null, 45));
        await client.GetAsync("users", TestContext.Current.CancellationToken);

        Assert.Equal(Now.AddSeconds(45), status.UnavailableUntil);
        Assert.False(status.ReadOnly);
    }

    [Fact]
    public async Task Read_only_maintenance_survives_successful_reads_and_ends_on_a_successful_write()
    {
        var (client, status, _) = Make(
            _ => Unavailable("read_only", 300),
            _ => StubHandler.Json(HttpStatusCode.OK, "{}"),
            _ => StubHandler.Json(HttpStatusCode.OK, "{}"));

        await client.PostAsync("users", new StringContent("{}"), TestContext.Current.CancellationToken);
        Assert.True(status.ReadOnly);
        Assert.Null(status.UnavailableUntil);

        await client.GetAsync("users", TestContext.Current.CancellationToken);
        Assert.True(status.ReadOnly); // reads work during read-only maintenance; they don't end it

        await client.PostAsync("users", new StringContent("{}"), TestContext.Current.CancellationToken);
        Assert.False(status.ReadOnly);
    }

    [Fact]
    public async Task Read_only_lapses_when_its_window_passes()
    {
        var (client, status, clock) = Make(_ => Unavailable("read_only", 300));
        await client.PostAsync("users", new StringContent("{}"), TestContext.Current.CancellationToken);
        clock.Now = Now.AddMinutes(6);
        Assert.False(status.ReadOnly);
        Assert.True(status.CanWrite);
    }

    [Fact]
    public async Task Mfa_enrollment_required_is_reported_for_two_step()
    {
        var (client, status, _) = Make(_ => StubHandler.Json(HttpStatusCode.Forbidden, """{"error":{"code":"mfa_enrollment_required","message":"Enroll."}}"""));
        await client.GetAsync("users", TestContext.Current.CancellationToken);
        Assert.True(status.TwoStepRequired);
    }

    [Fact]
    public void Remote_client_flags_override_defaults_and_ignore_unknown_names()
    {
        var flags = new FeatureFlags();
        var changes = 0;
        flags.Changed += (_, _) => changes++;

        flags.Apply(new Dictionary<string, bool> { ["webhooks"] = false, ["passkeys"] = true, ["not_a_flag"] = true });

        Assert.False(flags.Webhooks);
        Assert.True(flags.Passkeys);
        Assert.True(flags.Billing);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Banners_stack_most_severe_first_and_count_down()
    {
        var clock = new ManualClock(Now);
        var system = new SystemStatus(clock);
        var version = new ApiVersionStatus();
        system.ReportUnavailable(TimeSpan.FromSeconds(12), readOnly: false);
        system.ReportAnnouncement(new Announcement("Maintenance tonight.", AnnouncementLevel.Warning));
        version.ReportUnsupported();

        var banners = ShellViewModel.BannersFor(version, system, twoStepRequired: true, clock).ToList();

        Assert.Equal([BannerKind.UpdateRequired, BannerKind.TwoStepRequired, BannerKind.Unavailable, BannerKind.Announcement], banners.Select(b => b.Kind));
        Assert.True(banners[0].Blocking && banners[1].Blocking);
        Assert.Equal("Substratal is briefly unavailable. Retrying in 12s.", banners[2].Message);
        Assert.True(banners[3].Dismissible);
    }

    [Fact]
    public void Update_available_stops_being_dismissible_14_days_before_sunset()
    {
        var clock = new ManualClock(Now);
        var version = new ApiVersionStatus();
        version.ReportDeprecated(Now, Now.AddDays(10));
        var banner = Assert.Single(ShellViewModel.BannersFor(version, new SystemStatus(clock), false, clock));
        Assert.Equal(BannerKind.UpdateAvailable, banner.Kind);
        Assert.False(banner.Dismissible);
    }
}

public class StepUpTests
{
    /// <summary>Answers the prompt with a fixed sequence of proofs, recording what the API said to each.</summary>
    sealed class ScriptedPrompt(params StepUpProof[] proofs) : IStepUpPrompt
    {
        public int Prompts;
        public List<StepUpOutcome> Outcomes { get; } = [];

        public async Task<bool> ConfirmAsync(Func<StepUpProof, CancellationToken, Task<StepUpOutcome>> verify, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Prompts);
            foreach (var proof in proofs)
            {
                var outcome = await verify(proof, cancellationToken);
                Outcomes.Add(outcome);
                if (outcome.Succeeded) return true;
            }
            return false;
        }
    }

    static HttpResponseMessage StepUpRequired() =>
        StubHandler.Json(HttpStatusCode.Forbidden, """{"error":{"code":"reauthentication_required","message":"Confirm it's you.","details":{"max_age_seconds":600}}}""");

    static HttpResponseMessage Reauthenticated(string token) =>
        StubHandler.Json(HttpStatusCode.OK, $$"""{"token_type":"Bearer","access_token":"{{token}}","expires_in":900,"mfa_verified_at":"2026-12-17T12:00:00Z"}""");

    /// <summary>The auth client (sign-in, re-authenticate) and the API pipeline (step-up → bearer) on one scripted transport.</summary>
    static async Task<(HttpClient Api, StubHandler Stub)> MakeAsync(IStepUpPrompt prompt, params Func<HttpRequestMessage, HttpResponseMessage>[] afterSignIn)
    {
        var stub = new StubHandler([_ => StubHandler.Json(HttpStatusCode.OK, StubHandler.Session("at_1", "rt_1")), .. afterSignIn]);
        var session = new SessionManager(new HttpClient(stub) { BaseAddress = ApiEnvironment.Production.BaseUrl }, new MemoryTokenStore(), TimeProvider.System);
        await session.SignInAsync("dana@example.com", "pw", cancellationToken: TestContext.Current.CancellationToken);
        var api = new HttpClient(new StepUpHandler(session, prompt) { InnerHandler = new BearerHandler(session) { InnerHandler = stub } })
        {
            BaseAddress = ApiEnvironment.Production.BaseUrl,
        };
        return (api, stub);
    }

    [Fact]
    public async Task Reauthentication_required_prompts_reauthenticates_and_replays_with_the_new_token()
    {
        var prompt = new ScriptedPrompt(StepUpProof.Totp("123456"));
        var (api, stub) = await MakeAsync(prompt,
            _ => StepUpRequired(),                                        // POST /users/{id}/suspend
            _ => Reauthenticated("at_2"),                                 // POST /auth/reauthenticate
            _ => StubHandler.Json(HttpStatusCode.OK, """{"id":"usr_1","status":"suspended"}""")); // replay

        var response = await api.PostAsync("users/usr_1/suspend", new StringContent("""{"reason":"abuse"}"""), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, prompt.Prompts);
        Assert.Equal("""{"code":"123456"}""", stub.Bodies[2]);
        Assert.Equal("Bearer at_2", stub.Requests[^1].Headers.Authorization!.ToString());
        Assert.Equal("""{"reason":"abuse"}""", stub.Bodies[^1]); // the original body went again
    }

    [Fact]
    public async Task A_wrong_code_is_reported_and_the_person_can_try_again()
    {
        var prompt = new ScriptedPrompt(StepUpProof.Totp("000000"), StepUpProof.Recovery("abcd-efgh"));
        var (api, _) = await MakeAsync(prompt,
            _ => StepUpRequired(),
            _ => StubHandler.Json(HttpStatusCode.Unauthorized, """{"error":{"code":"invalid_mfa_code","message":"Wrong."}}"""),
            _ => Reauthenticated("at_2"),
            _ => StubHandler.Json(HttpStatusCode.NoContent, ""));

        var response = await api.DeleteAsync("users/usr_1", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(prompt.Outcomes[0].Succeeded);
        Assert.Equal("That code didn't work. Check it and try again.", prompt.Outcomes[0].Message);
        Assert.True(prompt.Outcomes[1].Succeeded);
    }

    [Fact]
    public async Task Cancelling_returns_the_original_403()
    {
        var (api, _) = await MakeAsync(new ScriptedPrompt(), _ => StepUpRequired());
        var response = await api.DeleteAsync("users/usr_1", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Other_403s_pass_through_without_a_prompt()
    {
        var prompt = new ScriptedPrompt(StepUpProof.Totp("123456"));
        var (api, _) = await MakeAsync(prompt, _ => StubHandler.Json(HttpStatusCode.Forbidden, """{"error":{"code":"forbidden","message":"No."}}"""));
        var response = await api.GetAsync("users", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, prompt.Prompts);
    }
}

public class ErrorStateTests
{
    [Fact]
    public async Task Reading_an_error_leaves_the_body_readable_for_the_generated_client()
    {
        // Regression: disposing the content stream here made Kiota throw ObjectDisposedException on every error.
        using var response = StubHandler.Json(HttpStatusCode.Unauthorized, """{"error":{"code":"invalid_mfa_code","message":"Wrong."}}""");
        Assert.Equal("invalid_mfa_code", (await ApiError.TryReadAsync(response, TestContext.Current.CancellationToken))?.Code);

        await using var stream = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
        using var reader = new StreamReader(stream);
        Assert.Contains("invalid_mfa_code", await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_403_is_a_forbidden_state_with_the_spec_copy_and_no_retry()
    {
        var state = ErrorState.From(new ApiError(403, "forbidden", "No.", "req_1", null));
        Assert.Equal(ErrorKind.Forbidden, state.Kind);
        Assert.Equal("You don't have permission to do that.", state.Message);
        Assert.False(state.CanRetry);
        Assert.Equal("req_1", state.RequestId);
    }

    [Fact]
    public void A_version_conflict_offers_reload_and_reapply()
    {
        var state = ErrorState.From(new ApiError(409, "version_conflict", "", null, null));
        Assert.Equal(ErrorKind.Conflict, state.Kind);
        Assert.Equal(["Reload", "Re-apply"], state.Actions);
    }

    [Fact]
    public void An_unknown_code_falls_back_to_the_request_id_message()
    {
        var state = ErrorState.From(new ApiError(500, "brand_new_code", "boom", "req_9", null));
        Assert.Equal(ErrorKind.General, state.Kind);
        Assert.Equal("Something went wrong on our side. Request ID req_9", state.Message);
        Assert.True(state.CanRetry);
    }

    [Fact]
    public void Network_failures_are_offline_and_cancellation_is_nothing()
    {
        Assert.Equal(ErrorKind.Offline, ErrorState.From(new HttpRequestException("no route"))!.Kind);
        Assert.Null(ErrorState.From(new OperationCanceledException()));
    }
}
