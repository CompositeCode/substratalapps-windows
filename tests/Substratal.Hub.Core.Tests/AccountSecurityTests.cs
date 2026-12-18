using System.Net;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Bundle;
using Substratal.Hub.Core.Api;
using Substratal.Hub.Core.Api.Generated;
using Substratal.Hub.Core.Capabilities;
using Substratal.Hub.Core.ViewModels;
using Xunit;

namespace Substratal.Hub.Core.Tests;

public class AccountSecurityTests
{
    /// <summary>The real generated client over a scripted transport, with SystemStateHandler in place as in the app.</summary>
    internal static (SubstratalApiClient Api, StubHandler Stub) Api(params Func<HttpRequestMessage, HttpResponseMessage>[] responses)
    {
        var stub = new StubHandler(responses);
        var pipeline = new SystemStateHandler(new SystemStatus(TimeProvider.System)) { InnerHandler = stub };
        var adapter = new DefaultRequestAdapter(new AnonymousAuthenticationProvider(), httpClient: new HttpClient(pipeline))
        {
            BaseUrl = "https://api.substratalapps.com",
        };
        return (new SubstratalApiClient(adapter), stub);
    }

    static SystemStatus Status() => new(TimeProvider.System);

    [Theory]
    [InlineData("Substratal-Windows/0.1.0 (Microsoft Windows 10.0.26100)", "Substratal for Windows")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 14_5) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15", "Safari on macOS")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36 Edg/131.0", "Edge on Windows")]
    [InlineData("curl/8.7.1", "curl")]
    [InlineData(null, "Unknown device")]
    public void Sessions_show_a_recognizable_device_name(string? userAgent, string expected) =>
        Assert.Equal(expected, DeviceName.FromUserAgent(userAgent));

    [Fact]
    public async Task Turning_on_two_step_shows_the_qr_then_the_recovery_codes_once()
    {
        var (api, stub) = Api(
            _ => StubHandler.Json(HttpStatusCode.OK, """{"secret":"JBSWY3DPEHPK3PXP","otpauth_uri":"otpauth://totp/Substratal:dana@example.com?secret=JBSWY3DPEHPK3PXP&issuer=Substratal","expires_in":600}"""),
            _ => StubHandler.Json(HttpStatusCode.OK, """{"mfa_enabled":true,"recovery_codes":["aaaa-1111","bbbb-2222"]}"""),
            _ => StubHandler.Json(HttpStatusCode.Forbidden, """{"error":{"code":"forbidden","message":""}}""")); // capabilities refresh, irrelevant here
        var status = Status();
        status.ReportTwoStepRequired(true);
        var vm = new EnableTwoFactorViewModel(api, new CapabilitiesService(api), status);

        await vm.StartAsync();
        Assert.Equal(EnableTwoFactorStep.Scan, vm.Step);
        Assert.Equal("JBSW Y3DP EHPK 3PXP", vm.GroupedSecret);
        Assert.StartsWith("otpauth://totp/", vm.OtpauthUri);
        Assert.Equal("https://api.substratalapps.com/users/me/mfa/totp", stub.Requests[0].RequestUri!.ToString());

        vm.Code = "123456";
        await vm.ConfirmAsync();
        Assert.Equal(EnableTwoFactorStep.RecoveryCodes, vm.Step);
        Assert.Equal(["aaaa-1111", "bbbb-2222"], vm.RecoveryCodes);
        Assert.Contains("\"code\":\"123456\"", stub.Bodies[1]);
        Assert.False(status.TwoStepRequired); // enrolling lifts the staff block

        Assert.False(vm.FinishCommand.CanExecute(null)); // gated on "I've saved these"
        vm.SavedRecoveryCodes = true;
        vm.Finish();
        Assert.Empty(vm.RecoveryCodes);
        Assert.Null(vm.Secret);
    }

    [Fact]
    public async Task A_first_method_needs_a_fresh_sign_in()
    {
        var (api, _) = Api(_ => StubHandler.Json(HttpStatusCode.Forbidden, """{"error":{"code":"recent_sign_in_required","message":"Sign in again."}}"""));
        var vm = new EnableTwoFactorViewModel(api, new CapabilitiesService(api), Status());
        await vm.StartAsync();
        Assert.True(vm.NeedsFreshSignIn);
        Assert.Equal("Sign in again to turn on two-step verification.", vm.Message);
        Assert.Equal(EnableTwoFactorStep.Start, vm.Step);
    }

    [Fact]
    public async Task A_wrong_first_code_keeps_the_scan_step()
    {
        var (api, _) = Api(
            _ => StubHandler.Json(HttpStatusCode.OK, """{"secret":"S","otpauth_uri":"otpauth://totp/x","expires_in":600}"""),
            _ => StubHandler.Json(HttpStatusCode.Unauthorized, """{"error":{"code":"invalid_mfa_code","message":"Wrong."}}"""));
        var vm = new EnableTwoFactorViewModel(api, new CapabilitiesService(api), Status());
        await vm.StartAsync();
        vm.Code = "000000";
        await vm.ConfirmAsync();
        Assert.Equal(EnableTwoFactorStep.Scan, vm.Step);
        Assert.StartsWith("That code didn't work.", vm.Message);
    }

    [Fact]
    public async Task Signing_out_other_sessions_keeps_this_one_and_says_how_many()
    {
        var sessions = """{"data":[{"id":"ses_1","current":true,"user_agent":"Substratal-Windows/0.1.0 (Windows)"},{"id":"ses_2","current":false,"user_agent":"curl/8"}]}""";
        var (api, stub) = Api(
            _ => StubHandler.Json(HttpStatusCode.OK, """{"revoked":2}"""),
            _ => StubHandler.Json(HttpStatusCode.OK, """{"id":"usr_1","mfa_enabled":true}"""),
            _ => StubHandler.Json(HttpStatusCode.OK, sessions));
        var vm = new SecurityViewModel(api, new CapabilitiesService(api), Status());

        await vm.SignOutOthersAsync();

        Assert.Contains("\"keep_current\":true", stub.Bodies[0]);
        Assert.Equal("Signed out of 2 other sessions.", vm.Notice);
        Assert.Equal(2, vm.Sessions.Count);
        Assert.True(vm.Sessions[0].Current);
        Assert.False(vm.Sessions[0].CanRevoke);
    }

    [Fact]
    public async Task Errors_for_statuses_an_operation_does_not_declare_keep_their_code()
    {
        // POST /users/{id}/mfa/totp declares 200, 400 and 409, not 403: Kiota throws a bare ApiException for it.
        var (api, _) = Api(_ => StubHandler.Json(HttpStatusCode.Forbidden, """{"error":{"code":"mfa_enrollment_required","message":"Enroll."}}""", ("X-Request-Id", "req_42")));
        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => api.Users["me"].Mfa.Totp.PostAsync());

        Assert.IsNotType<Api.Generated.Models.Error>(thrown);
        var error = ApiError.Of(thrown);
        Assert.Equal("mfa_enrollment_required", error?.Code);
        Assert.Equal("req_42", error?.RequestId);
        Assert.Equal(ErrorKind.Forbidden, ErrorState.From(thrown)!.Kind);
    }
}
