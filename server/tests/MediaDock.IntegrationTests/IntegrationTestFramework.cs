using System.Reflection;
using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: TestFramework("MediaDock.IntegrationTests.IntegrationTestFramework", "MediaDock.IntegrationTests")]

namespace MediaDock.IntegrationTests;

public sealed class IntegrationTestFramework(IMessageSink messageSink) : XunitTestFramework(messageSink)
{
    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assemblyName)
    {
        DisposalTracker.Add(new SharedPostgreSqlLifetime());
        return base.CreateExecutor(assemblyName);
    }

    private sealed class SharedPostgreSqlLifetime : IDisposable
    {
        public void Dispose() => SharedPostgreSql.DisposeShared();
    }
}