import { useMemo } from "react";
import { page, record, type Memory, type Page } from "./graphql";
import { useEvery } from "./useEvery";
import { Value } from "./Grid";

/** A record opened from a grid or reached by following a reference. */
export type Opened = { memory: string; structure: string; id: number };

/**
 * The record at the end of the trail, every field in full, and the graph around it: what it refers to, and which records
 * in its memory refer to it. Following either adds to the trail; the trail leads back.
 */
export function RecordPanel({ trail, memories, onOpen, onBack, onClose }: {
  trail: Opened[]; memories: Memory[]; onOpen: (o: Opened) => void; onBack: (n: number) => void; onClose: () => void;
}) {
  const at = trail[trail.length - 1];
  const memory = memories.find((m) => m.name === at.memory);
  const structure = memory?.structures.find((s) => s.slug === at.structure);

  // Every field of the memory that points at this structure: those records refer to this one.
  const pointing = useMemo(
    () => (memory?.structures ?? []).flatMap((s) => s.fields.filter((f) => f.target === at.structure).map((f) => ({ structure: s, field: f }))),
    [memory, at.structure],
  );

  const shown = useEvery(async () => {
    if (!memory || !structure) return null;
    const [found, ...back] = await Promise.all([
      record(memory, structure, at.id),
      ...pointing.map((p) => page(memory, p.structure, { where: [`${p.field.slug}=${at.id}`], take: 20, skip: 0 })),
    ]);
    return { found, back: back as Page[] };
  }, 5000, [at.memory, at.structure, at.id]);

  const follow = (target: string, id: number) => onOpen({ memory: at.memory, structure: target, id });

  return (
    <aside className="panel">
      <div className="panel-head">
        <nav className="trail">
          {trail.map((t, n) => (
            <button key={n} className={n === trail.length - 1 ? "crumb here" : "crumb"} onClick={() => onBack(n)}>
              {t.structure} {t.id}
            </button>
          ))}
        </nav>
        <button className="close" onClick={onClose} title="close">×</button>
      </div>
      {!structure && <p className="muted pad">This agent can't see {at.memory}/{at.structure}.</p>}
      {shown.error && <p className="bad pad">{shown.error}</p>}
      {structure && shown.data && !shown.data.found && <p className="muted pad">There's no {at.structure} {at.id} any more.</p>}
      {structure && shown.data?.found && (
        <>
          <h3>{shown.data.found.label ?? `${structure.name} ${at.id}`}</h3>
          <p className="muted small">
            {at.memory} / {structure.name} #{at.id} · version {String(shown.data.found.version)} · {String(shown.data.found.updatedBy ?? "")}
          </p>
          <dl>
            {structure.fields.map((f) => (
              <div key={f.field} className="pair">
                <dt>{f.name}</dt>
                <dd className={`cell ${f.type} full`}>
                  <Value value={shown.data!.found![f.field]} kind={f.type} target={f.target} onFollow={follow} />
                </dd>
              </div>
            ))}
          </dl>
          {pointing.length > 0 && <h4>Referred to by</h4>}
          {pointing.map((p, n) => {
            const back = shown.data!.back[n];
            return (
              <div key={`${p.structure.slug}.${p.field.slug}`} className="backlinks">
                <span className="muted small">{p.structure.name} · {p.field.name} ({back?.total ?? 0})</span>
                <span className="links">
                  {(back?.records ?? []).map((r) => (
                    <button key={r.id} className="link" onClick={() => onOpen({ memory: at.memory, structure: p.structure.slug, id: r.id })}>
                      {r.label ?? `#${r.id}`}
                    </button>
                  ))}
                </span>
              </div>
            );
          })}
        </>
      )}
    </aside>
  );
}

