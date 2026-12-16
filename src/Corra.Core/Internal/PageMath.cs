namespace Corra.Internal
{
    /// <summary>Offset paging (operations that take <c>offset</c> + <c>limit</c> and answer a list).</summary>
    public static class PageMath
    {
        /// <summary>The next page's offset as a token, or <c>null</c> when this page was the last (empty, or shorter than the limit).</summary>
        public static string? NextOffset(long? offset, long? limit, int? count)
        {
            if (count == null || count.Value == 0) return null;
            if (limit.HasValue && count.Value < limit.Value) return null;
            return ((offset ?? 0) + count.Value).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
