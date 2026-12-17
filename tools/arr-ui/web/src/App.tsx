import { useMemo, useState } from "react";
import { AGENTS, MEMORIES, ask, type Agent, type Memory } from "./graphql";
import { useEvery } from "./useEvery";
import { Grid } from "./Grid";
import { RecordPanel, type Opened } from "./RecordPanel";
import { Console } from "./Console";

/** What the main area shows: one agent's memories, or every memory there is. */
type Choice = { agent: number } | "all";

export function App() {
  const [finished, setFinished] = useState(false);
  const [choice, setChoice] = useState<Choice | null>(null);
  const agents = useEvery(() => ask<{ agents: Agent[] }>(AGENTS, { all: finished }).then((d) => d.agents), 2000, [finished]);
  const everything = useEvery(() => ask<{ memories: Memory[] }>(MEMORIES).then((d) => d.memories), 10000, []);
  const server = useEvery(() => fetch("/ui.json").then((r) => r.json() as Promise<{ server: string; dev: boolean }>), 60000, []);

  const list = agents.data ?? [];
  const chosen = choice ?? (list.length > 0 ? { agent: list[0].agent } : "all");
  const agent = chosen === "all" ? undefined : list.find((a) => a.agent === chosen.agent);
  const memories = chosen === "all" ? everything.data ?? [] : agent?.memories ?? [];

  return (
    <div className="app">
      <header>
        <h1>swarm-arr</h1>
        {server.data?.dev && <span className="badge dev" title="the development set: separate brains, folders and ports">dev</span>}
        <span className={agents.error ? "pulse down" : "pulse"} title={agents.error ?? "up to date"} />
        <span className="muted">{agents.error ? `can't reach the server: ${agents.error}` : `${list.filter(running).length} running`}</span>
        {server.data && <span className="muted server" title="the server this page asks">{server.data.server}</span>}
        <label className="toggle">
          <input type="checkbox" checked={finished} onChange={(e) => setFinished(e.target.checked)} /> finished ones too
        </label>
      </header>
      <aside>
        {list.length === 0 && !agents.loading && <p className="muted pad">No agents are running.</p>}
        {list.map((a) => (
          <AgentCard key={a.agent} agent={a} chosen={chosen !== "all" && chosen.agent === a.agent} onChoose={() => setChoice({ agent: a.agent })} />
        ))}
        <button className={chosen === "all" ? "card all chosen" : "card all"} onClick={() => setChoice("all")}>
          <strong>Every memory</strong>
          <span className="muted">{everything.data ? `${everything.data.length} memories` : "…"}</span>
        </button>
      </aside>
      <main>
        {chosen !== "all" && !agent && <p className="muted pad">That agent isn't in the list any more.</p>}
        {agent && (
          <section className="agent-head">
            <h2>
              {agent.brain} <span className="muted">agent {agent.agent} · {agent.model}</span> <State state={agent.state} />
            </h2>
            <p className="status">{agent.status ?? <span className="muted">hasn't said what it's doing</span>}</p>
          </section>
        )}
        <Memories key={chosen === "all" ? "all" : chosen.agent} memories={memories} everything={everything.data ?? memories} />
      </main>
    </div>
  );
}

function running(a: Agent) {
  return !["stopped", "ended", "failed"].includes(a.state);
}

function AgentCard({ agent, chosen, onChoose }: { agent: Agent; chosen: boolean; onChoose: () => void }) {
  return (
    <button className={chosen ? "card chosen" : "card"} onClick={onChoose}>
      <span className="row">
        <strong>{agent.brain}</strong>
        <State state={agent.state} />
      </span>
      <span className="status">{agent.status ?? "…"}</span>
      <span className="muted small">
        #{agent.agent} · {agent.model} · up {since(agent.started)}
        {agent.lastActive && ` · quiet ${since(agent.lastActive)}`}
      </span>
    </button>
  );
}

function State({ state }: { state: string }) {
  return <span className={`state ${state}`}>{state}</span>;
}

/** Tabs for each memory's structures, the grid of the one chosen, and the record opened from it. */
function Memories({ memories, everything }: { memories: Memory[]; everything: Memory[] }) {
  const tabs = useMemo(() => memories.flatMap((m) => m.structures.map((s) => ({ memory: m, structure: s, key: `${m.name}/${s.slug}` }))), [memories]);
  const [tab, setTab] = useState<string | null>(null);
  const [opened, setOpened] = useState<Opened[]>([]);
  const [showConsole, setShowConsole] = useState(false);
  const current = tabs.find((t) => t.key === tab) ?? tabs[0];

  if (tabs.length === 0) return <p className="muted pad">{memories.length ? "Its memories have no structures yet." : "No memories."}</p>;
  // A reference can point anywhere in its memory, not only at the structures this agent may use.
  const full = (m: Memory) => everything.find((e) => e.name === m.name) ?? m;

  return (
    <div className="memories">
      <nav className="tabs">
        {memories.map((m) => (
          <span key={m.name} className="tab-group" title={m.description ?? ""}>
            <span className="memory-name">{m.name}</span>
            {m.structures.map((s) => {
              const key = `${m.name}/${s.slug}`;
              return (
                <button key={key} className={current.key === key && !showConsole ? "tab chosen" : "tab"} onClick={() => { setTab(key); setShowConsole(false); }}>
                  {s.name} <span className="count">{s.records}</span>
                </button>
              );
            })}
          </span>
        ))}
        <button className={showConsole ? "tab chosen console-tab" : "tab console-tab"} onClick={() => setShowConsole(true)}>GraphQL</button>
      </nav>
      <div className="split">
        <div className="grid-area">
          {showConsole ? (
            <Console memory={current.memory} structure={current.structure} />
          ) : (
            <Grid key={current.key} memory={current.memory} structure={current.structure} onOpen={(o) => setOpened([o])} />
          )}
        </div>
        {opened.length > 0 && (
          <RecordPanel
            trail={opened}
            memories={memories.map(full)}
            onOpen={(o) => setOpened((t) => [...t, o])}
            onBack={(n) => setOpened((t) => t.slice(0, n + 1))}
            onClose={() => setOpened([])}
          />
        )}
      </div>
    </div>
  );
}

export function since(at: string | null): string {
  if (!at) return "";
  const s = Math.max(0, Math.round((Date.now() - Date.parse(at)) / 1000));
  if (s < 60) return `${s}s`;
  if (s < 3600) return `${Math.floor(s / 60)}m`;
  if (s < 86400) return `${Math.floor(s / 3600)}h ${Math.floor((s % 3600) / 60)}m`;
  return `${Math.floor(s / 86400)}d`;
}
