using System.Net;
using System.Net.Http.Json;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Projects;

public sealed class BuildPoliciesTests
{
    private const string Build = "0609b952-1397-4640-95ec-e00a01b2c241";
    private static readonly Guid Repository = Guid.NewGuid();

    private sealed class PolicyApi(string kind) : HttpMessageHandler, IEntraAccess
    {
        public Task<string> Get(Guid tenant, CancellationToken ct)
        {
            Assert.Equal(Pilot.Scope.Tenant, tenant);
            return Task.FromResult("fixture");
        }
        public void Forget(Guid tenant) => Assert.Equal(Pilot.Scope.Tenant, tenant);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var url = request.RequestUri!.OriginalString;
            Assert.StartsWith(Pilot.Scope.Url + "/_apis/git/", url);
            static HttpResponseMessage Ok(object payload) => new(HttpStatusCode.OK) { Content = JsonContent.Create(payload) };
            if (url.Contains("/repositories/reader?", StringComparison.Ordinal))
            {
                return Task.FromResult(Ok(new { id = Repository, name = "reader", project = new { name = kind == "other" ? "elsewhere" : "proof" } }));
            }

            Assert.Contains($"policy/configurations?repositoryId={Repository:D}&refName=refs%2Fheads%2Fmain&policyType={Build}", url);
            if (kind == "denied")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            }

            object[] value = kind switch
            {
                "none" => [],
                "missing" => [new { type = new { id = Build } }],
                _ => [new { type = new { id = Build }, isEnabled = true, isBlocking = true, settings = new { buildDefinitionId = 42 } },
                    new { type = new { id = Build }, isEnabled = true, isBlocking = false, settings = new { buildDefinitionId = 25 } }]
            };
            var response = Ok(new { count = kind == "wrong-count" ? 0 : value.Length, value });
            if (kind == "next")
            {
                response.Headers.Add("x-ms-continuationtoken", "further");
            }

            return Task.FromResult(response);
        }
    }

    [Theory]
    [InlineData("required")]
    [InlineData("none")]
    public async Task ProjectChecks_ShouldReadOnlyRequiredBuilds_WhenInspectingOneTargetBranch(string kind)
    {
        using var api = new PolicyApi(kind);
        using var http = new HttpClient(api);
        var checks = new BuildPolicies(new AzureQueries(http, api));
        var result = await checks.Required(Pilot.Scope, Pilot.Work.Map.Targets[0], default);
        if (kind == "none")
        {
            Assert.Empty(result);
        }
        else
        {
            Assert.Equal(42, Assert.Single(result));
        }
    }

    [Theory]
    [InlineData("other")]
    [InlineData("denied")]
    [InlineData("missing")]
    [InlineData("next")]
    [InlineData("wrong-count")]
    public async Task ProjectChecks_ShouldNeverInferNoCi_WhenPolicyReadIsIncomplete(string kind)
    {
        using var api = new PolicyApi(kind);
        using var http = new HttpClient(api);
        var checks = new BuildPolicies(new AzureQueries(http, api));
        await Assert.ThrowsAsync<FlowException>(() => checks.Required(Pilot.Scope, Pilot.Work.Map.Targets[0], default));
    }
}
