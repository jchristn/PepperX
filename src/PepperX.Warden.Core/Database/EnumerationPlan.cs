namespace PepperX.Warden.Core.Database
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What one enumeration reads: the provider's handwritten fragments (table, column list, scope predicate, paging
    /// clause) that <see cref="EnumerationExecutor"/> assembles into the count, cursor, and page queries.
    /// </summary>
    public class EnumerationPlan
    {
        /// <summary>
        /// Table name.
        /// </summary>
        public string Table { get; }

        /// <summary>
        /// Column list for the page query.
        /// </summary>
        public string Columns { get; }

        /// <summary>
        /// Scope predicate (for example <c>tenantguid = @tenantguid</c>), or empty for a global enumeration.
        /// </summary>
        public string Predicate { get; }

        /// <summary>
        /// Values for the parameters in <see cref="Predicate"/>.
        /// </summary>
        public Dictionary<string, object?> Parameters { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);

        /// <summary>
        /// Column behind the name orderings, or null when the resource has no name ordering.
        /// </summary>
        public string? NameColumn { get; }

        /// <summary>
        /// Columns the <c>Search</c> filter matches, case-insensitively.
        /// </summary>
        public string[] SearchColumns { get; }

        /// <summary>
        /// The provider's paging clause, using <c>@take</c> and <c>@skip</c>.
        /// </summary>
        public string Paging { get; }

        /// <summary>
        /// Instantiate a plan.
        /// </summary>
        /// <param name="table">Table name.</param>
        /// <param name="columns">Column list.</param>
        /// <param name="predicate">Scope predicate, or empty.</param>
        /// <param name="nameColumn">Name ordering column, or null.</param>
        /// <param name="searchColumns">Search columns.</param>
        /// <param name="paging">Paging clause.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public EnumerationPlan(string table, string columns, string predicate, string? nameColumn, string[] searchColumns, string paging)
        {
            Table = table ?? throw new ArgumentNullException(nameof(table));
            Columns = columns ?? throw new ArgumentNullException(nameof(columns));
            Predicate = predicate ?? String.Empty;
            NameColumn = nameColumn;
            SearchColumns = searchColumns ?? Array.Empty<string>();
            Paging = paging ?? throw new ArgumentNullException(nameof(paging));
        }

        /// <summary>
        /// Add a parameter value for the predicate.
        /// </summary>
        /// <param name="name">Parameter name without the <c>@</c>.</param>
        /// <param name="value">Value.</param>
        /// <returns>This plan.</returns>
        public EnumerationPlan With(string name, object? value)
        {
            Parameters[name] = value;
            return this;
        }
    }
}
