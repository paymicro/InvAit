using Xunit;
using Xunit.Sdk;
using Xunit.v3;

[assembly: Parallelization(Mode = ParallelMode.All, MaxThreads = 16)]

// Assembly fixture, NOT a [ModuleInitializer]: the module initializer runs in the MTP controller
// process as well, which loads UIBlazor.dll before coverlet instruments it — coverlet.MTP then
// excludes the assembly as "already loaded" and the coverage report loses the UIBlazor package.
// The fixture is created in the test host process, after instrumentation.
[assembly: AssemblyFixture(typeof(UIBlazor.Tests.TestSetup))]