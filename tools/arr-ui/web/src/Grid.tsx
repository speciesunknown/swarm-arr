import { useState } from "react";
import { page, type Field, type Link, type Memory, type Row, type Structure } from "./graphql";
import { useEvery, useSettled } from "./useEvery";
import type { Opened } from "./RecordPanel";

const TAKE = 50;

/** A grid made from a structure's fields: search, sort by any column, page through, open a record or follow a reference. */
export function Grid({ memory, structure, onOpen }: { memory: Memory; structure: Structure; onOpen: (o: Opened) => void }) {
  const [typed, setTyped] = useState("");
  const [where, setWhere] = useState("");
  const [sort, setSort] = useState<string>("-updated");
  const [skip, setSkip] = useState(0);
  const q = useSettled(typed.trim(), 300);
  const settledWhere = useSettled(where, 500);
  const filters = settledWhere.split(";").map((w) => w.trim()).filter(Boolean);

  const rows = useEvery(
    () => page(memory, structure, { q: q || undefined, where: filters.length ? filters : undefined, sort, take: TAKE, skip }),
    5000,
    [memory.field, structure.field, q, filters.join(";"), sort, skip],
  );

  const columns: Column[] = [
    { key: "id", title: "id", sort: "id", kind: "Int" },
    ...structure.fields.map((f) => ({ key: f.field, title: f.name, sort: f.type === "References" ? null : f.slug, kind: f.type, field: f })),
    { key: "updated", title: "updated", sort: "updated", kind: "DateTime" },
    { key: "updatedBy", title: "by", sort: "updated-by", kind: "Text" },
  ];
  const total = rows.data?.total ?? 0;

  const sortBy = (c: Column) => {
    if (!c.sort) return;
    setSort(sort === c.sort ? `-${c.sort}` : c.sort);
    setSkip(0);
  };

  return (
    <div className="grid">
      <div className="grid-tools">
        <input className="search" placeholder={`Search ${structure.name.toLowerCase()}…`} value={typed} onChange={(e) => { setTyped(e.target.value); setSkip(0); }} />
        <input className="where" placeholder="where: field=value; points[gte]=2" value={where} onChange={(e) => { setWhere(e.target.value); setSkip(0); }} title="filters, separated by ;  ops: eq ne like in gt gte lt lte null" />
        <span className="muted small">
          {rows.error ? <span className="bad">{rows.error}</span> : `${total} record${total === 1 ? "" : "s"}`}
          {rows.loading && " · loading"}
        </span>
        <span className="pager">
          <button disabled={skip === 0} onClick={() => setSkip(Math.max(0, skip - TAKE))}>‹</button>
          <span className="small">{total ? `${skip + 1}–${Math.min(skip + TAKE, total)}` : "0"}</span>
          <button disabled={skip + TAKE >= total} onClick={() => setSkip(skip + TAKE)}>›</button>
        </span>
      </div>
      {structure.description && <p className="muted small description">{structure.description}</p>}
      <div className="table-wrap">
        <table>
          <thead>
            <tr>
              {columns.map((c) => (
                <th key={c.key} className={c.sort ? "sortable" : ""} onClick={() => sortBy(c)} title={c.field ? `${c.field.slug}: ${c.field.type}${c.field.target ? ` → ${c.field.target}` : ""}` : ""}>
                  {c.title}
                  {sort === c.sort && " ▲"}
                  {sort === `-${c.sort}` && " ▼"}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {(rows.data?.records ?? []).map((r) => (
              <tr key={r.id} onClick={() => onOpen({ memory: memory.name, structure: structure.slug, id: r.id })}>
                {columns.map((c) => (
                  <td key={c.key} className={`cell ${c.kind}`}>
                    <Cell row={r} column={c} onFollow={(target, id) => onOpen({ memory: memory.name, structure: target, id })} />
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
        {rows.data && rows.data.records.length === 0 && <p className="muted pad">Nothing{q || filters.length ? " matches" : " here yet"}.</p>}
      </div>
    </div>
  );
}

type Column = { key: string; title: string; sort: string | null; kind: string; field?: Field };

function Cell({ row, column, onFollow }: { row: Row; column: Column; onFollow: (target: string, id: number) => void }) {
  return <Value value={row[column.key]} kind={column.kind} target={column.field?.target ?? null} onFollow={onFollow} />;
}

/** One value, as its type shows best. A reference is a chip that opens the record it points at. */
export function Value({ value, kind, target, onFollow }: { value: unknown; kind: string; target: string | null; onFollow: (target: string, id: number) => void }) {
  if (value === null || value === undefined || (Array.isArray(value) && value.length === 0)) return <span className="none">–</span>;
  if (target) {
    const links = (Array.isArray(value) ? value : [value]) as Link[];
    return (
      <span className="links">
        {links.map((l) => (
          <button key={l.id} className="link" onClick={(e) => { e.stopPropagation(); onFollow(target, l.id); }} title={`${target} ${l.id}`}>
            {l.label ?? `#${l.id}`}
          </button>
        ))}
      </span>
    );
  }
  if (kind === "Bool") return <span className={value ? "yes" : "no"}>{value ? "✓" : "✗"}</span>;
  if (kind === "DateTime" && typeof value === "string") return <span title={value}>{new Date(value).toLocaleString()}</span>;
  return <span className="text">{String(value)}</span>;
}
