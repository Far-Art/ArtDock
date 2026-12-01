using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: TestFramework("ArtDock.Tests.WpfWarmUp", "ArtDock.Tests")]

namespace ArtDock.Tests;

/// <summary>
/// Runs xUnit as usual, but first sets up WPF's controls, once, on a thread of their own.
/// </summary>
/// <remarks>
/// WPF can deadlock when two threads meet a control for the first time together: one runs the
/// control's static constructor (<c>ScrollViewer</c>'s builds its template), which waits for the
/// BAML schema's lock, while the other holds that lock to read a property of the same control
/// out of a theme, and waits for the constructor. The UI tests each run on an STA thread of their
/// own and in parallel, so now and then a run stopped there for good. Done before any
/// test starts, there is no constructor left for two threads to meet in.
/// </remarks>
public sealed class WpfWarmUp(IMessageSink diagnosticMessageSink) : XunitTestFramework(diagnosticMessageSink)
{
    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assemblyName) =>
        new Executor(assemblyName, SourceInformationProvider, DiagnosticMessageSink);

    private static void SetUpControls()
    {
        ExceptionDispatchInfo? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                foreach (var type in typeof(FrameworkElement).Assembly.GetTypes())
                {
                    if (typeof(DependencyObject).IsAssignableFrom(type) && !type.ContainsGenericParameters)
                    {
                        RuntimeHelpers.RunClassConstructor(type.TypeHandle);
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        failure?.Throw();    }

    private sealed class Executor(AssemblyName assemblyName, ISourceInformationProvider sourceInformationProvider, IMessageSink diagnosticMessageSink)
        : XunitTestFrameworkExecutor(assemblyName, sourceInformationProvider, diagnosticMessageSink)
    {
        protected override void RunTestCases(
            IEnumerable<IXunitTestCase> testCases,
            IMessageSink executionMessageSink,
            ITestFrameworkExecutionOptions executionOptions)
        {
            SetUpControls();
            base.RunTestCases(testCases, executionMessageSink, executionOptions);
        }
    }
}
