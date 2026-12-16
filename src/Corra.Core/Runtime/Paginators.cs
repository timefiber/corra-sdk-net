using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Corra
{
    /// <summary>Pages or items of a list operation, fetched lazily as you enumerate (<c>await foreach</c>).</summary>
    public interface IPaginatedEnumerable<out T> : IAsyncEnumerable<T>
    {
    }

    /// <summary>A list operation's paginator, like <c>Amazon.Runtime.IPaginator</c>: every page, or every item across pages.</summary>
    public interface IPaginator<out TResponse, out TItem>
    {
        /// <summary>Every page (response), first to last.</summary>
        IPaginatedEnumerable<TResponse> Responses { get; }

        /// <summary>Every item across the pages.</summary>
        IPaginatedEnumerable<TItem> Items { get; }
    }

    /// <summary>A paginator over a token-paged operation (generated code builds one per list operation).</summary>
    public sealed class Paginator<TResponse, TItem> : IPaginator<TResponse, TItem>
    {
        private readonly Func<string?, CancellationToken, Task<TResponse>> _fetch;
        private readonly Func<TResponse, string?> _next;
        private readonly Func<TResponse, IEnumerable<TItem>?> _items;
        private readonly string? _firstToken;

        /// <summary>
        /// Creates the paginator. <paramref name="fetch"/> gets one page for a token (<c>null</c>: the first page);
        /// <paramref name="next"/> reads the next page's token (<c>null</c> or empty: the last page).
        /// </summary>
        public Paginator(Func<string?, CancellationToken, Task<TResponse>> fetch, Func<TResponse, string?> next,
            Func<TResponse, IEnumerable<TItem>?> items, string? firstToken = null)
        {
            _fetch = fetch;
            _next = next;
            _items = items;
            _firstToken = firstToken;
        }

        /// <inheritdoc />
        public IPaginatedEnumerable<TResponse> Responses => new Enumerable<TResponse>(PagesAsync);

        /// <inheritdoc />
        public IPaginatedEnumerable<TItem> Items => new Enumerable<TItem>(ItemsAsync);

        private async IAsyncEnumerable<TResponse> PagesAsync([EnumeratorCancellation] CancellationToken ct)
        {
            var token = _firstToken;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                var page = await _fetch(token, ct).ConfigureAwait(false);
                yield return page;
                token = _next(page);
                if (string.IsNullOrEmpty(token)) yield break;
                if (!seen.Add(token!))
                {
                    throw new CorraClientException("The service returned a page token it already returned; stopping to avoid a loop.");
                }
            }
        }

        private async IAsyncEnumerable<TItem> ItemsAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var page in PagesAsync(ct).ConfigureAwait(false))
            {
                var items = _items(page);
                if (items == null) continue;
                foreach (var item in items) yield return item;
            }
        }

        private sealed class Enumerable<T> : IPaginatedEnumerable<T>
        {
            private readonly Func<CancellationToken, IAsyncEnumerable<T>> _source;

            public Enumerable(Func<CancellationToken, IAsyncEnumerable<T>> source) { _source = source; }

            public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
                _source(cancellationToken).GetAsyncEnumerator(cancellationToken);
        }
    }
}
