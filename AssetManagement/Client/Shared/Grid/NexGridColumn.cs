using System.Globalization;
using System.Linq.Expressions;
using AssetManagement.Shared.Helpers;

namespace AssetManagement.Client.Shared.Grid
{
    public enum NexGridAlign { Left, Center, Right }

    /// <summary>
    /// How a cell is drawn. Text is written as text, so a value can never inject markup. Image
    /// treats the value as a picture's URL — a thumbnail that opens full size — and draws a
    /// placeholder when it is empty. Link shows the value as the text of a link to the column's
    /// <see cref="NexGridColumn{TItem}.Href"/>, opened in a new tab. Badge draws the value as a
    /// Bootstrap badge coloured by the column's <see cref="NexGridColumn{TItem}.BadgeClass"/>.
    /// </summary>
    public enum NexGridCellKind { Text, Image, Link, Badge }

    /// <summary>
    /// One column of a <see cref="NexGrid{TItem}"/>, declared in C# against the row type.
    ///
    /// The grid itself is JavaScript and never sees <typeparamref name="TItem"/>: each row is
    /// projected through these columns into plain values before it crosses to the browser. That
    /// keeps formatting (dates, enums) in C# where the rest of the app does it, and means a row
    /// ships only the fields a column shows — not every property of the entity.
    /// </summary>
    public sealed class NexGridColumn<TItem>
    {
        /// <param name="value">
        /// An expression rather than a delegate so a server-paged grid can read the property it
        /// names: <c>e => e.Name</c> sorts and searches as OData's <c>Name</c>. Anything that is not
        /// a plain property chain — <c>e => e.First + " " + e.Last</c> — still displays, but cannot
        /// be sorted or searched on the server, since there is no one field to ask for.
        /// </param>
        public NexGridColumn(string header, Expression<Func<TItem, object?>> value)
        {
            Header = header;
            Value = value.Compile();
            (Field, FieldType) = MemberPath(value.Body);
        }

        public string Header { get; }

        /// <summary>What the column sorts, searches and filters on.</summary>
        public Func<TItem, object?> Value { get; }

        /// <summary>
        /// The OData property path behind the column ("Name", "Company/Code"), or null when the value
        /// is computed. Server-paged grids sort, search and filter through this. Set it to point a
        /// computed column at a field it can be ordered by, or to null to keep a column off the server.
        /// </summary>
        public string? Field { get; init; }

        /// <summary>The property's type, nullable unwrapped — decides how the server filters it.</summary>
        public Type? FieldType { get; }

        /// <summary>
        /// Optional text shown in place of <see cref="Value"/>. Use it when the displayed form would
        /// sort wrongly — "05-01-2026" sorts before "12-12-2025" — so the grid sorts on the raw
        /// value and shows this. Dates get <c>ToDisplayDate()</c> without asking.
        /// </summary>
        public Func<TItem, string?>? Display { get; init; }

        /// <summary>Pixel width. Unset lets the grid size it.</summary>
        public int? Width { get; init; }

        public int? MinWidth { get; init; }

        public NexGridAlign Align { get; init; } = NexGridAlign.Left;

        /// <summary>
        /// <see cref="NexGridCellKind.Image"/> for a photo column; pair it with Sortable = false and
        /// Exportable = false, since neither means anything for a picture.
        /// </summary>
        public NexGridCellKind Kind { get; init; } = NexGridCellKind.Text;

        /// <summary>For a <see cref="NexGridCellKind.Link"/> column: where the row's link goes, or null for no link.</summary>
        public Func<TItem, string?>? Href { get; init; }

        /// <summary>For a <see cref="NexGridCellKind.Link"/> column: icon classes drawn before the text.</summary>
        public string? LinkIcon { get; init; }

        /// <summary>
        /// For a <see cref="NexGridCellKind.Badge"/> column: the classes after "badge" for this row,
        /// e.g. "bg-success". The pages' existing StatusClass helpers slot straight in.
        /// </summary>
        public Func<TItem, string?>? BadgeClass { get; init; }

        public bool Sortable { get; init; } = true;

        /// <summary>Offers the column's ⋮ filter. <see cref="FilterOptions"/> makes it a dropdown.</summary>
        public bool Filterable { get; init; }

        public IReadOnlyList<string>? FilterOptions { get; init; }

        /// <summary>Starts hidden; the user can still show it from the Columns menu.</summary>
        public bool Hidden { get; init; }

        public bool Exportable { get; init; } = true;

        /// <summary>
        /// The value as it crosses to the browser. The grid sorts, searches and EXPORTS this rather
        /// than the displayed text, so dates go as year-first text: it sorts correctly and still
        /// reads cleanly in an exported sheet, where a full ISO timestamp would not.
        /// </summary>
        internal static object? ToWire(object? value) => value switch
        {
            null => null,
            string or bool => value,
            DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            Enum e => e.ToString(),
            sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal => value,
            _ => value.ToString()
        };

        /// <summary>
        /// "Name" for <c>e => e.Name</c>, "Company/Code" for <c>e => e.Company.Code</c>; null for
        /// anything else. The boxing Convert the compiler adds around a value-type property is
        /// looked through, or every int, date and enum column would count as computed.
        /// </summary>
        private static (string? Path, Type? Type) MemberPath(Expression body)
        {
            if (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
                body = convert.Operand;

            if (body is not MemberExpression member) return (null, null);

            var type = Nullable.GetUnderlyingType(member.Type) ?? member.Type;
            var names = new Stack<string>();
            Expression? current = member;
            while (current is MemberExpression m)
            {
                // Not a database column: OData would accept a sort or filter on it and EF would then
                // fail to translate it — a 500 instead of a page. [NotMapped] and get-only computed
                // properties are caught here; one ignored in AppDbContext's fluent model is not
                // visible from the client, so its column must set Field = null itself.
                if (m.Member is System.Reflection.PropertyInfo { CanWrite: false }
                    || m.Member.GetCustomAttributes(inherit: true).Any(a => a.GetType().Name == "NotMappedAttribute"))
                    return (null, null);

                names.Push(m.Member.Name);
                current = m.Expression;
            }

            // A chain that does not end at the row parameter reads something else — a captured
            // variable, a static — and OData cannot ask for that.
            return current is ParameterExpression ? (string.Join('/', names), type) : (null, null);
        }

        /// <summary>The text shown for a value when no <see cref="Display"/> was given, or null to show the value as is.</summary>
        internal static string? DefaultDisplay(object? value) => value switch
        {
            DateTime d => d.ToDisplayDate(),
            DateOnly d => d.ToDisplayDate(),
            bool b => b ? "Yes" : "No",
            _ => null
        };

        /// <summary>FilterOptions for a yes/no column, matching how it is displayed.</summary>
        public static readonly IReadOnlyList<string> YesNo = new[] { "Yes", "No" };
    }

    /// <summary>
    /// A button in the grid's Actions column. The button is drawn by the grid; the click comes back
    /// to the page through <c>OnAction</c> with this <see cref="Key"/> and the row it was on.
    /// </summary>
    public sealed class NexGridAction<TItem>
    {
        public NexGridAction(string key, string title, string icon)
        {
            Key = key;
            Title = title;
            Icon = icon;
        }

        public string Key { get; }

        /// <summary>Tooltip and accessible name — the button shows only the icon.</summary>
        public string Title { get; }

        /// <summary>Icon classes, e.g. "bi bi-pencil".</summary>
        public string Icon { get; }

        /// <summary>Button classes after "btn btn-sm", e.g. "btn-outline-danger".</summary>
        public string CssClass { get; init; } = "btn-outline-secondary";

        /// <summary>Per-row visibility. Unset shows the button on every row.</summary>
        public Func<TItem, bool>? Visible { get; init; }
    }

    public readonly record struct NexGridActionArgs<TItem>(string Key, TItem Item);
}
