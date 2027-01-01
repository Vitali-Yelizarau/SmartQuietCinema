using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>What the processes of one application say together about its stored output.</summary>
    internal enum ApplicationAnswerState
    {
        /// <summary>No process of the application runs anymore.</summary>
        Ended,

        /// <summary>The application runs, but the system does not answer for it yet. Asking again later can succeed.</summary>
        NotAnswering,

        /// <summary>A query failed, or two processes contradict each other. Nothing may be concluded or changed.</summary>
        Unreadable,

        /// <summary>At least one process answered for both roles, and nothing speaks against it.</summary>
        Confirmed,
    }

    /// <summary>
    /// The stored output of an application, derived from all of its processes. The system stores one output for the whole application, but answers only through
    /// some of its processes, so neither the first process nor every process can decide alone.
    /// </summary>
    /// <param name="State">The common result.</param>
    /// <param name="Process">The process through which the application can be read and changed, or a running one when nothing is confirmed. Null when all ended.</param>
    /// <param name="Console">The output of the console role. Meaningful only when confirmed.</param>
    /// <param name="Multimedia">The output of the multimedia role. Meaningful only when confirmed.</param>
    internal sealed record ApplicationAnswer(ApplicationAnswerState State, IAudioApplication? Process, ApplicationPreference Console, ApplicationPreference Multimedia)
    {
        private static readonly ApplicationPreference Unknown = ApplicationPreference.Unconfirmed(ApplicationPreferenceState.Unknown);

        /// <summary>Gets the output of a role.</summary>
        /// <param name="role">The role.</param>
        public ApplicationPreference this[RoutedRenderRole role] => role == RoutedRenderRole.Console ? Console : Multimedia;

        /// <summary>
        /// Asks every process of one application. A process that does not answer is ignored only while another one answers and it does not play itself: the
        /// process with the active session is the best witness, so its silence makes the result uncertain.
        /// </summary>
        /// <param name="processes">The processes of one application. They are not disposed here.</param>
        /// <returns>The common result.</returns>
        public static ApplicationAnswer Ask(IEnumerable<IAudioApplication> processes)
        {
            ArgumentNullException.ThrowIfNull(processes);
            ApplicationAnswer[] answers = [.. from process in processes
                orderby process.Sessions.Any(session => session.IsActive) descending, process.Sessions.Count > 0 descending
                let console = Read(process, RoutedRenderRole.Console)
                let multimedia = Read(process, RoutedRenderRole.Multimedia)
                where console.State != ApplicationPreferenceState.ProcessEnded && multimedia.State != ApplicationPreferenceState.ProcessEnded
                select new ApplicationAnswer(Classify(console, multimedia), process, console, multimedia)];
            if (answers.Length == 0) return new(ApplicationAnswerState.Ended, null, Unknown, Unknown);

            ApplicationAnswer best = answers.FirstOrDefault(answer => answer.State == ApplicationAnswerState.Confirmed) ?? answers[0];
            bool isContradictory = answers.Any(answer => answer.State == ApplicationAnswerState.Confirmed && !(answer.Console.IsAssignment(best.Console.EndpointId) && answer.Multimedia.IsAssignment(best.Multimedia.EndpointId)));
            if (isContradictory || answers.Any(answer => answer.State == ApplicationAnswerState.Unreadable)) return best with { State = ApplicationAnswerState.Unreadable };
            bool isPlayerSilent = answers.Any(answer => answer.State == ApplicationAnswerState.NotAnswering && answer.Process!.Sessions.Any(session => session.IsActive));
            return isPlayerSilent ? best with { State = ApplicationAnswerState.NotAnswering } : best;
        }

        /// <summary>Reads an output without exceptions.</summary>
        /// <param name="process">The process.</param>
        /// <param name="role">The role.</param>
        /// <returns>The result. An exception is an unknown output, never the default one.</returns>
        public static ApplicationPreference Read(IAudioApplication process, RoutedRenderRole role)
        {
            try { return process.Read(role); }
            catch (Exception) { return Unknown; }
        }

        /// <summary>
        /// Combines both roles of one process. If only one role answers, the process was probably asked at the moment when the system began to know it, so asking
        /// again is right. Every other failure can hide a real setting.
        /// </summary>
        private static ApplicationAnswerState Classify(ApplicationPreference console, ApplicationPreference multimedia)
        {
            if (console.IsConfirmed && multimedia.IsConfirmed) return ApplicationAnswerState.Confirmed;
            return IsUnderstood(console) && IsUnderstood(multimedia) ? ApplicationAnswerState.NotAnswering : ApplicationAnswerState.Unreadable;
            static bool IsUnderstood(ApplicationPreference preference) => preference.IsConfirmed || preference.State == ApplicationPreferenceState.NotAnswering;
        }
    }
}
