using System.Collections.Generic;

namespace Corra.Mcp
{
    /// <summary>One Warehouse MCP tool as its published catalogue describes it (see <see cref="WarehouseMcpCatalog.AllTools"/>).</summary>
    public sealed class WarehouseMcpTool
    {
        /// <summary>Creates it.</summary>
        public WarehouseMcpTool(string name, string title, IReadOnlyList<string> arguments, IReadOnlyList<string> requiredArguments, bool readOnly, bool idempotent)
        {
            Name = name;
            Title = title;
            Arguments = arguments;
            RequiredArguments = requiredArguments;
            ReadOnly = readOnly;
            Idempotent = idempotent;
        }

        /// <summary>The tool's name, for example <c>query_metric</c>.</summary>
        public string Name { get; }

        /// <summary>Its title for people.</summary>
        public string Title { get; }

        /// <summary>Every argument it takes.</summary>
        public IReadOnlyList<string> Arguments { get; }

        /// <summary>The arguments it requires.</summary>
        public IReadOnlyList<string> RequiredArguments { get; }

        /// <summary>Whether it only reads (<c>readOnlyHint</c>).</summary>
        public bool ReadOnly { get; }

        /// <summary>Whether repeating it is safe (<c>idempotentHint</c>).</summary>
        public bool Idempotent { get; }

        /// <inheritdoc />
        public override string ToString() => Name;
    }
}
