using Amazon.CDK;
using Amazon.CDK.Assertions;
using Cdklabs.CdkNag;

namespace Sensus.Infra.Tests;

public sealed class SensusInfraStackTests
{
    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "infra", "assets", "night-switch")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("No se encontró la raíz del repositorio con infra/assets/night-switch.");
    }

    [Fact]
    public void DefaultHttpApiStage_ConfiguresThrottlingDefaultsAndPassesCdkNag()
    {
        var previousCwd = Directory.GetCurrentDirectory();
        var repoRoot = ResolveRepoRoot();
        try
        {
            Directory.SetCurrentDirectory(repoRoot);
            var app = new App();
            var stack = new SensusInfraStack(app, "TestStack", new StackProps
            {
                Env = new Amazon.CDK.Environment
                {
                    Account = "123456789012",
                    Region = "us-east-2"
                }
            });

            Validations.Of(app).AddPlugins(new AwsSolutionsChecks(app, new NagPackProps { Verbose = true }));
            var assembly = app.Synth();
            Assert.NotNull(assembly);

            var template = Template.FromStack(stack);
            template.HasResourceProperties("AWS::ApiGatewayV2::Stage", new Dictionary<string, object>
            {
                ["StageName"] = "$default",
                ["DefaultRouteSettings"] = new Dictionary<string, object>
                {
                    ["ThrottlingRateLimit"] = 50,
                    ["ThrottlingBurstLimit"] = 100
                }
            });
            template.HasResourceProperties("AWS::Lambda::Function", new Dictionary<string, object>
            {
                ["FunctionName"] = "sensus-api-prod"
            });
            template.HasResourceProperties("AWS::Lambda::Function", new Dictionary<string, object>
            {
                ["FunctionName"] = "sensus-api-standby-prod"
            });
        }
        finally
        {
            Directory.SetCurrentDirectory(previousCwd);
        }
    }

    [Fact]
    public void DefaultHttpApiStage_ReadsThrottlingFromContext()
    {
        var previousCwd = Directory.GetCurrentDirectory();
        var repoRoot = ResolveRepoRoot();
        try
        {
            Directory.SetCurrentDirectory(repoRoot);
            var app = new App(new AppProps
            {
                Context = new Dictionary<string, object>
                {
                    ["apiThrottleRate"] = "75",
                    ["apiThrottleBurst"] = "150"
                }
            });
            var stack = new SensusInfraStack(app, "TestCustomThrottleStack", new StackProps
            {
                Env = new Amazon.CDK.Environment
                {
                    Account = "123456789012",
                    Region = "us-east-2"
                }
            });

            var template = Template.FromStack(stack);
            template.HasResourceProperties("AWS::ApiGatewayV2::Stage", new Dictionary<string, object>
            {
                ["StageName"] = "$default",
                ["DefaultRouteSettings"] = new Dictionary<string, object>
                {
                    ["ThrottlingRateLimit"] = 75,
                    ["ThrottlingBurstLimit"] = 150
                }
            });
        }
        finally
        {
            Directory.SetCurrentDirectory(previousCwd);
        }
    }

    // Spec 064 (FR-064-05): purga diaria con invocación directa y mínimo privilegio.
    [Fact]
    public void AccountPurgeSchedule_InvokesApiFunctionWithInternalSchedulerEvent()
    {
        var previousCwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(ResolveRepoRoot());
            var app = new App();
            var stack = new SensusInfraStack(app, "PurgeStack", new StackProps
            {
                Env = new Amazon.CDK.Environment { Account = "123456789012", Region = "us-east-2" }
            });
            Validations.Of(app).AddPlugins(new AwsSolutionsChecks(app, new NagPackProps { Verbose = true }));
            Assert.NotNull(app.Synth());

            var template = Template.FromStack(stack);
            template.HasResourceProperties("AWS::Scheduler::Schedule", new Dictionary<string, object>
            {
                ["Name"] = "sensus-account-purge-prod",
                ["ScheduleExpression"] = "cron(30 9 * * ? *)",
                ["ScheduleExpressionTimezone"] = "America/Mexico_City"
            });

            string payload = SensusInfraStack.BuildAccountPurgeEvent();
            Assert.Contains("\"apiId\":\"sensus-internal-scheduler\"", payload, StringComparison.Ordinal);
            Assert.Contains("\"rawPath\":\"/internal/maintenance/account-purge\"", payload, StringComparison.Ordinal);
        }
        finally
        {
            Directory.SetCurrentDirectory(previousCwd);
        }
    }
}
