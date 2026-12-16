using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Corra
{
    /// <summary>What a waiter makes of one answer.</summary>
    public enum WaiterState
    {
        /// <summary>Not there yet: poll again.</summary>
        Retry,

        /// <summary>The wanted state: stop and return the answer.</summary>
        Success,

        /// <summary>A state the resource will not leave: stop and throw <see cref="CorraWaiterException"/>.</summary>
        Failure,
    }

    /// <summary>
    /// One rule of a waiter: when the value at <see cref="Pointer"/> (a JSON Pointer into the answer) is one of
    /// <see cref="Values"/>, the wait ends in <see cref="State"/>.
    /// </summary>
    public sealed class WaiterAcceptor<T>
    {
        private readonly Func<T, string?> _read;

        /// <summary>Creates the rule.</summary>
        /// <param name="pointer">Where the status is in the answer, for example <c>/status</c> or <c>/load/status</c>.</param>
        /// <param name="read">Reads that value (generated).</param>
        /// <param name="state">Success or Failure.</param>
        /// <param name="values">The values that end the wait.</param>
        /// <param name="contractValues">Every value the contract allows there (for checks and docs).</param>
        public WaiterAcceptor(string pointer, Func<T, string?> read, WaiterState state, IReadOnlyList<string> values, IReadOnlyList<string> contractValues)
        {
            Pointer = pointer;
            _read = read ?? throw new ArgumentNullException(nameof(read));
            State = state;
            Values = values;
            ContractValues = contractValues;
        }

        /// <summary>A JSON Pointer into the answer.</summary>
        public string Pointer { get; }

        /// <summary>What a match means.</summary>
        public WaiterState State { get; }

        /// <summary>The values that match.</summary>
        public IReadOnlyList<string> Values { get; }

        /// <summary>Every value the contract allows at <see cref="Pointer"/>.</summary>
        public IReadOnlyList<string> ContractValues { get; }

        /// <summary>The value at <see cref="Pointer"/> in an answer (wire form), or <c>null</c>.</summary>
        public string? Read(T answer) => _read(answer);

        /// <summary>Whether the answer matches.</summary>
        public bool Matches(T answer)
        {
            var v = _read(answer);
            return v != null && Values.Any(x => string.Equals(x, v, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>A waiter: the operation it polls, its rules and timing (generated from the contract or the SDK's waiter list).</summary>
    public sealed class WaiterDefinition<T>
    {
        /// <summary>Creates the definition.</summary>
        public WaiterDefinition(string name, string operation, TimeSpan delay, TimeSpan maxDelay, TimeSpan maxWait, bool notFoundIsFailure,
            params WaiterAcceptor<T>[] acceptors)
        {
            Name = name;
            Operation = operation;
            Delay = delay;
            MaxDelay = maxDelay;
            MaxWait = maxWait;
            NotFoundIsFailure = notFoundIsFailure;
            Acceptors = acceptors;
        }

        /// <summary>The waiter's name, for example <c>DatabaseAvailable</c>.</summary>
        public string Name { get; }

        /// <summary>The operation it polls, for example <c>GetDatabase</c>.</summary>
        public string Operation { get; }

        /// <summary>The first wait between polls.</summary>
        public TimeSpan Delay { get; }

        /// <summary>The longest wait between polls (the wait doubles up to it).</summary>
        public TimeSpan MaxDelay { get; }

        /// <summary>How long to wait in all, unless the caller says otherwise.</summary>
        public TimeSpan MaxWait { get; }

        /// <summary>A 404 while waiting ends the wait as a failure (Corra DBaaS's waiters).</summary>
        public bool NotFoundIsFailure { get; }

        /// <summary>The rules, in order: the first that matches decides.</summary>
        public IReadOnlyList<WaiterAcceptor<T>> Acceptors { get; }

        /// <summary>What an answer means: the first matching rule's state, else Retry.</summary>
        public WaiterState Accept(T answer)
        {
            foreach (var a in Acceptors)
            {
                if (a.Matches(answer)) return a.State;
            }
            return WaiterState.Retry;
        }

        /// <summary>The answer's watched values, for messages: <c>/status=creating</c>.</summary>
        public string Describe(T answer) =>
            string.Join(", ", Acceptors.Select(a => a.Pointer).Distinct().Select(p => $"{p}={Acceptors.First(a => a.Pointer == p).Read(answer) ?? "null"}"));
    }

    /// <summary>Polls an operation until its answer reaches a wanted state, like the AWS SDK waiters.</summary>
    public static class Waiter
    {
        /// <summary>
        /// Polls with <paramref name="definition"/>'s rules and timing until a success state (returns the answer), a
        /// failure state, a 404 when the definition says so, or <paramref name="maxWait"/> (default: the definition's).
        /// </summary>
        /// <exception cref="CorraWaiterException">A failure state, the resource is gone, or the wait ran out of time.</exception>
        public static async Task<T> WaitAsync<T>(WaiterDefinition<T> definition, Func<CancellationToken, Task<T>> poll, TimeSpan? maxWait,
            CancellationToken cancellationToken)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            Func<CancellationToken, Task<T>> guarded = poll;
            if (definition.NotFoundIsFailure)
            {
                guarded = async ct =>
                {
                    try
                    {
                        return await poll(ct).ConfigureAwait(false);
                    }
                    catch (ResourceNotFoundException e)
                    {
                        throw new CorraWaiterException($"{definition.Name}: {definition.Operation} answered {(int)e.StatusCode} {e.ErrorCode}: the resource is gone.",
                            null, timedOut: false, e);
                    }
                };
            }
            return await WaitAsync(definition.Name, guarded, definition.Accept, definition.Delay, definition.MaxDelay,
                maxWait ?? definition.MaxWait, cancellationToken, definition.Describe).ConfigureAwait(false);
        }

        /// <summary>
        /// Calls <paramref name="poll"/> until <paramref name="accept"/> says Success (returns the answer) or Failure
        /// (throws), waiting between polls from <paramref name="minDelay"/> doubling to <paramref name="maxDelay"/>
        /// (with jitter), for at most <paramref name="maxWait"/>.
        /// </summary>
        /// <exception cref="CorraWaiterException">A failure state, or <paramref name="maxWait"/> passed.</exception>
        public static async Task<T> WaitAsync<T>(string name, Func<CancellationToken, Task<T>> poll, Func<T, WaiterState> accept,
            TimeSpan minDelay, TimeSpan maxDelay, TimeSpan maxWait, CancellationToken cancellationToken, Func<T, string>? describe = null)
        {
            if (minDelay <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(minDelay));
            if (maxDelay < minDelay) maxDelay = minDelay;
            var watch = Stopwatch.StartNew();
            var delay = minDelay;
            for (var polls = 1; ; polls++)
            {
                var answer = await poll(cancellationToken).ConfigureAwait(false);
                var state = accept(answer);
                if (state == WaiterState.Success) return answer;
                var what = describe?.Invoke(answer) ?? "not the wanted state";
                if (state == WaiterState.Failure)
                {
                    throw new CorraWaiterException($"{name}: stopped at a state it will not leave ({what}).", answer, timedOut: false);
                }
                var left = maxWait - watch.Elapsed;
                if (left <= TimeSpan.Zero)
                {
                    throw new CorraWaiterException($"{name}: still {what} after {maxWait} ({polls} polls).", answer, timedOut: true);
                }
                var jittered = TimeSpan.FromMilliseconds(delay.TotalMilliseconds * (0.8 + 0.4 * RetryPolicy.Random01()));
                await RetryPolicy.Delay(jittered < left ? jittered : left, cancellationToken).ConfigureAwait(false);
                delay = TimeSpan.FromMilliseconds(Math.Min(maxDelay.TotalMilliseconds, delay.TotalMilliseconds * 2));
            }
        }
    }
}
