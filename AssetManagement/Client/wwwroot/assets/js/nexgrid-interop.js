// Bridges the <NexGrid> Blazor component to the NexGrid browser bundle — window.TableX, served by
// the NexGrid.AspNetCore package on the Server at _content/NexGrid.AspNetCore/tablex.global.js.
//
// Rows arrive already projected by C#:
//   { __id: "12", __actions: ["view", "edit"], c0: "ACME", "$c0": "ACME", c1: "2026-01-05", "$c1": "05-01-2026" }
// cN is what a column sorts, searches, filters and exports on; "$cN" is what the cell shows.
// Nothing in here knows the entity, so nothing in here needs to change when a page does.

const grids = new Map();
let nextHandle = 0;

function textCell(key) {
    // A string return is written with textContent by the grid, so values cannot inject markup.
    return ({ row }) => {
        const shown = row.original[key];
        return shown == null ? "" : String(shown);
    };
}

// Only http(s) and same-site URLs are drawn as links or images: the URL comes from data, and an
// <a href> taking "javascript:" would be a script someone else wrote.
const safeUrl = url => typeof url === "string" && url !== "" && (/^https?:\/\//i.test(url) || !/^[a-z][a-z0-9+.-]*:/i.test(url));

// The column's text as a link to "@cN", opened in a new tab; plain text when there is no safe target.
function linkCell(textKey, hrefKey, icon) {
    return ({ row }) => {
        const text = row.original[textKey];
        const href = row.original[hrefKey];
        if (text == null || text === "") return "—";
        if (!safeUrl(href)) return String(text);

        const link = Object.assign(document.createElement("a"), { href, target: "_blank", rel: "noopener", className: "nexgrid-link" });
        if (icon) link.appendChild(Object.assign(document.createElement("i"), { className: icon }));
        link.appendChild(document.createTextNode(String(text)));
        link.addEventListener("click", e => e.stopPropagation());
        return link;
    };
}

// The value as a Bootstrap badge, coloured by "%cN" — the page's own status class, e.g. "bg-success".
function badgeCell(textKey, classKey) {
    return ({ row }) => {
        const text = row.original[textKey];
        if (text == null || text === "") return "";
        const badge = document.createElement("span");
        badge.className = `badge ${row.original[classKey] || "bg-secondary"}`;
        badge.textContent = String(text);
        return badge;
    };
}

// A thumbnail that opens the full picture.
function imageCell(key) {
    const safe = safeUrl;
    return ({ row }) => {
        const url = row.original[key];
        if (!safe(url)) {
            const placeholder = document.createElement("span");
            placeholder.className = "grid-avatar nexgrid-avatar-empty";
            placeholder.setAttribute("aria-hidden", "true");
            placeholder.appendChild(Object.assign(document.createElement("i"), { className: "bi bi-person" }));
            return placeholder;
        }

        const img = Object.assign(document.createElement("img"), { src: url, alt: "", className: "grid-avatar", loading: "lazy" });
        const link = Object.assign(document.createElement("a"), { href: url, target: "_blank", rel: "noopener", className: "grid-avatar-link", title: "View photo" });
        link.addEventListener("click", e => e.stopPropagation());
        link.appendChild(img);
        return link;
    };
}

function actionsCell(actions, dotnet) {
    const byKey = new Map(actions.map(a => [a.key, a]));
    return ({ row }) => {
        const wrap = document.createElement("div");
        wrap.className = "nexgrid-actions";
        for (const key of row.original.__actions || []) {
            const action = byKey.get(key);
            if (!action) continue;

            const button = document.createElement("button");
            button.type = "button";
            button.className = `btn btn-sm ${action.cssClass}`;
            button.title = action.title;
            button.setAttribute("aria-label", action.title);

            const icon = document.createElement("i");
            icon.className = action.icon;
            icon.setAttribute("aria-hidden", "true");
            button.appendChild(icon);

            // Stopped so a row-click handler, if one is ever added, does not also fire.
            button.addEventListener("click", e => {
                e.stopPropagation();
                dotnet.invokeMethodAsync("OnActionAsync", key, String(row.original.__id));
            });
            wrap.appendChild(button);
        }
        return wrap;
    };
}

function toColumn(c) {
    return {
        id: c.id,
        accessorKey: c.id,
        header: c.header,
        enableSorting: c.sortable,
        cell: c.kind === "image" ? imageCell("$" + c.id)
            : c.kind === "link" ? linkCell("$" + c.id, "@" + c.id, c.linkIcon)
            : c.kind === "badge" ? badgeCell("$" + c.id, "%" + c.id)
            : textCell("$" + c.id),
        meta: {
            align: c.align,
            width: c.width ?? undefined,
            minWidth: c.minWidth ?? undefined,
            hidden: c.hidden,
            exportable: c.exportable,
            filterable: c.filterable,
            filterOptions: c.filterOptions ?? undefined
        }
    };
}

// nexgrid-theme.css shows the toolbar's menu buttons as icons only, at every width. The grid does
// not name those buttons itself — their visible text was the name — so name them here: the title
// is the tooltip, the aria-label is what a screen reader announces. The grid builds them once and
// keeps them, so this runs once per grid. The id suffix is the grid's own: `${uid}-${menu}-btn`.
const TOOLBAR_NAMES = { columns: "Columns", density: "Density", export: "Export" };

function nameToolbarButtons(host) {
    for (const [menu, name] of Object.entries(TOOLBAR_NAMES)) {
        const button = host.querySelector(`.tbx-toolbar button[id$="-${menu}-btn"]`);
        if (!button) continue;
        button.title = name;
        button.setAttribute("aria-label", name);
    }
}

// The app's dark mode is a class on <body> (theme.css), which the grid cannot see: it picks its
// theme once, when created. Follow the class instead, so switching modes restyles open grids too.
function followAppTheme(host) {
    const apply = () => {
        const root = host.querySelector(".tbx-root");
        if (root) root.classList.toggle("tbx-dark", document.body.classList.contains("dark-mode"));
    };
    apply();
    const observer = new MutationObserver(apply);
    observer.observe(document.body, { attributes: true, attributeFilter: ["class"] });
    return observer;
}

// __id, __actions, a link's "@cN" target and a badge's "%cN" colour are bookkeeping, not data. The
// grid's in-browser search matches every ENUMERABLE value of a row, so as plain properties they
// made a search for "edit" match every row that had an Edit button. Non-enumerable, they are still
// readable by getRowId and the cells that use them.
function prepareRows(rows) {
    for (const row of rows) {
        for (const key of Object.keys(row)) {
            if (key.startsWith("__") || key.startsWith("@") || key.startsWith("%")) {
                Object.defineProperty(row, key, { value: row[key], enumerable: false });
            }
        }
    }
    return rows;
}

export function create(host, config, rows, dotnet) {
    const TableX = window.TableX;
    if (!TableX) {
        throw new Error("The NexGrid bundle is not loaded. index.html must include _content/NexGrid.AspNetCore/tablex.global.js.");
    }

    const columns = config.columns.map(toColumn);
    if (config.actions.length > 0) {
        // "actions" is an id the grid reserves: never sorted, hidden, or exported.
        columns.push({
            id: "actions",
            header: config.actionsHeader,
            cell: actionsCell(config.actions, dotnet),
            meta: { align: "center" }
        });
    }

    // Server mode: no endpoint and no client-side paging, so every page, sort, search and filter
    // change goes to onQueryChange — i.e. to C#, which asks OData and answers with setPage. In
    // client mode the grid holds every row and does all of that itself.
    const mode = config.serverMode
        ? {
            data: [],
            total: 0,
            isLoading: true,
            onQueryChange: q => dotnet.invokeMethodAsync("OnQueryChangeAsync", q),
            onRetry: () => dotnet.invokeMethodAsync("RetryAsync")
        }
        : { data: prepareRows(rows), clientSidePagination: true };

    const grid = TableX.createTableX(host, {
        caption: config.caption,
        columns,
        ...mode,
        getRowId: r => String(r.__id),
        enableSelection: config.enableSelection === true,
        onSelectionChange: config.enableSelection ? ids => dotnet.invokeMethodAsync("OnSelectionChangedAsync", ids) : undefined,
        query: { page: 1, pageSize: config.pageSize, sort: [] },
        enableSearch: config.enableSearch,
        searchPlaceholder: config.searchPlaceholder ?? undefined,
        enableExport: config.enableExport,
        exportFileName: config.exportFileName ?? undefined,
        showSerialNumber: config.showSerialNumber,
        storageKey: config.storageKey ?? undefined,
        density: config.density,
        className: config.flat ? "nexgrid nexgrid-flat" : "nexgrid",
        locale: config.emptyText ? { emptyText: config.emptyText } : undefined
    });

    nameToolbarButtons(host);

    const handle = ++nextHandle;
    grids.set(handle, { grid, observer: followAppTheme(host) });
    return handle;
}

export function setRows(handle, rows) {
    const entry = grids.get(handle);
    if (entry) entry.grid.update({ data: prepareRows(rows) });
}

// Server mode: one page of rows and the total that matches, answering the latest query.
export function setPage(handle, rows, total) {
    const entry = grids.get(handle);
    if (entry) entry.grid.update({ data: prepareRows(rows), total, isLoading: false, error: false });
}

export function setLoading(handle) {
    const entry = grids.get(handle);
    if (entry) entry.grid.update({ isLoading: true, error: false });
}

export function setError(handle) {
    const entry = grids.get(handle);
    if (entry) entry.grid.update({ data: [], total: 0, isLoading: false, error: true });
}

// The bundle has no public "clear selection", only the Set its checkboxes read (grid.selected) and
// the method that reports it (emitSelection). Both are plain instance members of 0.3.1; if an
// upgrade renames them this fails loudly in the console rather than silently keeping the ticks.
export function clearSelection(handle) {
    const entry = grids.get(handle);
    if (!entry) return;
    entry.grid.selected.clear();
    entry.grid.render();
    entry.grid.emitSelection();
}

// Server mode: puts the grid back on its first page without asking C# again — C# already reloads
// when a page's fixed filter changes, and the grid's pager has to agree with what it was given.
export function resetToFirstPage(handle) {
    const entry = grids.get(handle);
    if (!entry) return;
    const q = entry.grid.getQuery();
    if (q.page !== 1) entry.grid.update({ query: { ...q, page: 1 } });
}

export function destroy(handle) {
    const entry = grids.get(handle);
    if (!entry) return;
    entry.observer.disconnect();
    entry.grid.destroy();
    grids.delete(handle);
}
