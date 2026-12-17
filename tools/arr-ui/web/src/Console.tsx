import { useState } from "react";
import { ask, pageQuery, type Memory, type Structure } from "./graphql";

/** Any GraphQL query, written by hand. It starts as the query the chosen grid uses. */
export function Console({ memory, structure }: { memory: Memory; structure: Structure }) {
  const [query, setQuery] = useState(() => pageQuery(memory, structure));
  const [variables, setVariables] = useState('{ "take": 10, "skip": 0 }');
  const [answer, setAnswer] = useState<string>("");
  const [busy, setBusy] = useState(false);

  const run = async () => {
    setBusy(true);
    try {
      setAnswer(JSON.stringify(await ask(query, variables.trim() ? JSON.parse(variables) : {}), null, 2));
    } catch (problem) {
      setAnswer(`error: ${problem instanceof Error ? problem.message : String(problem)}`);
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="console">
      <div className="console-inputs">
        <textarea className="query" spellCheck={false} value={query} onChange={(e) => setQuery(e.target.value)}
          onKeyDown={(e) => { if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) run(); }} />
        <textarea className="variables" spellCheck={false} value={variables} onChange={(e) => setVariables(e.target.value)} />
        <div className="row">
          <button className="run" onClick={run} disabled={busy}>{busy ? "Running…" : "Run (Ctrl+Enter)"}</button>
          <span className="muted small">Read only. Try <code>{"{ memories { name structures { slug records } } }"}</code> or <code>{"{ agents(all: true) { agent brain state } }"}</code></span>
        </div>
      </div>
      <pre className="answer">{answer}</pre>
    </div>
  );
}
