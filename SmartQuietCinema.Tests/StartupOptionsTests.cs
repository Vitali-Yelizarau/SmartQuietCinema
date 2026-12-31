using System.Runtime.Versioning;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Maui.WinUI.SingleInstance;

namespace SmartQuietCinema.Tests
{
    /// <summary>Tests the diagnostic arguments of the command line and the request of a later start to a running instance.</summary>
    [SupportedOSPlatform("windows")]
    public class StartupOptionsTests
    {
        /// <summary>Starts with the argument in different spellings. Every spelling must enable the mode. Prevents a dependency on upper and lower case.</summary>
        /// <param name="argument">The argument as the user types it.</param>
        [Theory]
        [InlineData("-Debug")]
        [InlineData("-debug")]
        [InlineData("-DEBUG")]
        [InlineData("-dEbUg")]
        public void ArgumentEnablesDiagnosticMode(string argument) => Assert.True(StartupOptions.Parse([argument]).IsDiagnosticMode);

        /// <summary>Starts with the argument among others. Its position must not matter. Prevents that only the first argument is read.</summary>
        [Fact]
        public void ArgumentIsFoundAmongOthers() => Assert.True(StartupOptions.Parse(["-Unknown", "value", "-debug"]).IsDiagnosticMode);

        /// <summary>Starts without an argument, as from the Start menu. The window must be the normal one.</summary>
        [Fact]
        public void NoArgumentsStartNormally() => Assert.False(StartupOptions.Parse([]).IsDiagnosticMode);

        /// <summary>Starts with similar or unrelated arguments. They must be ignored. Prevents a comparison that accepts a part of an argument.</summary>
        /// <param name="argument">An argument that is not the diagnostic one.</param>
        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("Debug")]
        [InlineData("--debug")]
        [InlineData("/debug")]
        [InlineData("-Debugger")]
        [InlineData("-Debug=true")]
        [InlineData(" -Debug")]
        [InlineData("-Release")]
        public void OtherArgumentsAreIgnored(string argument) => Assert.False(StartupOptions.Parse([argument]).IsDiagnosticMode);

        /// <summary>Starts with the argument for the normal window in different spellings. A new instance must be normal, and a running one must be asked to hide the controls.</summary>
        /// <param name="argument">The argument as the user types it.</param>
        [Theory]
        [InlineData("-NoDebug")]
        [InlineData("-nodebug")]
        [InlineData("-NODEBUG")]
        public void NormalArgumentRequestsTheNormalWindow(string argument)
        {
            StartupOptions options = StartupOptions.Parse([argument]);

            Assert.False(options.IsDiagnosticMode);
            Assert.Equal(DiagnosticModeCommand.Hide, options.DiagnosticCommand);
        }

        /// <summary>
        /// Starts with both arguments in either order. They must cancel each other: a new instance is normal, and a running one keeps its mode. Prevents a result
        /// that depends on the order.
        /// </summary>
        /// <param name="arguments">The arguments, separated by spaces.</param>
        [Theory]
        [InlineData("-Debug -NoDebug")]
        [InlineData("-NoDebug -Debug")]
        [InlineData("-debug -Unknown -NODEBUG -Debug")]
        public void ConflictingArgumentsCancelEachOther(string arguments)
        {
            StartupOptions options = StartupOptions.Parse(arguments.Split(' '));

            Assert.False(options.IsDiagnosticMode);
            Assert.Equal(DiagnosticModeCommand.Keep, options.DiagnosticCommand);
        }

        /// <summary>Starts without a diagnostic argument, or only with unknown ones. A running instance must keep its mode.</summary>
        /// <param name="arguments">The arguments, separated by spaces.</param>
        [Theory]
        [InlineData("")]
        [InlineData("-NoDebugger --nodebug /NoDebug NoDebug -No-Debug")]
        [InlineData("-Debugger --debug /debug")]
        public void OtherArgumentsRequestNothing(string arguments) => Assert.Equal(DiagnosticModeCommand.Keep, StartupOptions.Parse(arguments.Split(' ')).DiagnosticCommand);

        /// <summary>A later start asks a running instance for the controls. The instance must see the request exactly once.</summary>
        [Fact]
        public void RequestReachesTheRunningInstanceOnce()
        {
            string name = CreateName();
            using var running = new DiagnosticModeRequest(name);
            using (var later = new DiagnosticModeRequest(name)) later.Send(DiagnosticModeCommand.Show);

            Assert.Equal(DiagnosticModeCommand.Show, running.Take());
            Assert.Equal(DiagnosticModeCommand.Keep, running.Take());
        }

        /// <summary>A later start asks a running instance to hide the controls. The instance must see exactly this request, and only once.</summary>
        [Fact]
        public void HidingReachesTheRunningInstanceOnce()
        {
            string name = CreateName();
            using var running = new DiagnosticModeRequest(name);
            using (var later = new DiagnosticModeRequest(name)) later.Send(DiagnosticModeCommand.Hide);

            Assert.Equal(DiagnosticModeCommand.Hide, running.Take());
            Assert.Equal(DiagnosticModeCommand.Keep, running.Take());
        }

        /// <summary>Two starts ask for opposite modes before the running instance reads them. The later one must count. Prevents that an old request wins.</summary>
        /// <param name="first">The first request.</param>
        /// <param name="last">The last request.</param>
        [Theory]
        [InlineData(DiagnosticModeCommand.Show, DiagnosticModeCommand.Hide)]
        [InlineData(DiagnosticModeCommand.Hide, DiagnosticModeCommand.Show)]
        public void LastUnreadRequestCounts(DiagnosticModeCommand first, DiagnosticModeCommand last)
        {
            string name = CreateName();
            using var running = new DiagnosticModeRequest(name);
            using (var one = new DiagnosticModeRequest(name)) one.Send(first);
            using (var two = new DiagnosticModeRequest(name)) two.Send(last);

            Assert.Equal(last, running.Take());
        }

        /// <summary>A start with conflicting arguments sends nothing, and an earlier request stays valid.</summary>
        [Fact]
        public void KeepSendsNothing()
        {
            string name = CreateName();
            using var running = new DiagnosticModeRequest(name);
            using var later = new DiagnosticModeRequest(name);
            later.Send(DiagnosticModeCommand.Hide);
            later.Send(DiagnosticModeCommand.Keep);

            Assert.Equal(DiagnosticModeCommand.Hide, running.Take());
        }

        /// <summary>A later start does not ask for the controls. The running instance must stay as it is. Prevents that every activation enables the mode.</summary>
        [Fact]
        public void NoRequestWithoutTheArgument()
        {
            string name = CreateName();
            using var running = new DiagnosticModeRequest(name);
            using var later = new DiagnosticModeRequest(name);

            Assert.Equal(DiagnosticModeCommand.Keep, running.Take());
        }

        /// <summary>A request is sent to a version that does not know it and thus has no event. A later instance must not inherit the request.</summary>
        [Fact]
        public void RequestDisappearsWithItsSender()
        {
            string name = CreateName();
            using (var later = new DiagnosticModeRequest(name)) later.Send(DiagnosticModeCommand.Show);
            using var next = new DiagnosticModeRequest(name);

            Assert.Equal(DiagnosticModeCommand.Keep, next.Take());
        }

        /// <summary>Another object already uses the name. The start must continue without the request. Prevents a crash because of a convenience function.</summary>
        [Fact]
        public void UnusableNameIsHarmless()
        {
            string name = CreateName();
            using var other = new Mutex(false, name + ".Diagnostics", new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true });
            using var request = new DiagnosticModeRequest(name);

            request.Send(DiagnosticModeCommand.Show);

            Assert.Equal(DiagnosticModeCommand.Keep, request.Take());
        }

        /// <summary>Creates object names that no other test and no running application uses.</summary>
        /// <returns>The common part of the names.</returns>
        private static string CreateName() => $"SmartQuietCinema.Tests.{Guid.NewGuid():N}";
    }
}
