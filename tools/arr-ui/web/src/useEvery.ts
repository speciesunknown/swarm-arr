import { useEffect, useRef, useState } from "react";

/** Runs load now and every so often, keeping the last answer and the last problem. Changing deps starts again. */
export function useEvery<T>(load: () => Promise<T>, ms: number, deps: unknown[]): { data: T | undefined; error: string | null; loading: boolean; again: () => void } {
  const [data, setData] = useState<T>();
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [tick, setTick] = useState(0);
  const latest = useRef(load);
  latest.current = load;

  useEffect(() => {
    let live = true;
    let timer: number | undefined;
    setLoading(true);
    const run = async () => {
      try {
        const answer = await latest.current();
        if (live) {
          setData(answer);
          setError(null);
        }
      } catch (problem) {
        if (live) setError(problem instanceof Error ? problem.message : String(problem));
      } finally {
        if (live) {
          setLoading(false);
          timer = window.setTimeout(run, ms);
        }
      }
    };
    run();
    return () => {
      live = false;
      window.clearTimeout(timer);
    };
  }, [...deps, tick, ms]);

  return { data, error, loading, again: () => setTick((t) => t + 1) };
}

/** A value that settles: it changes only once the given one has stopped changing for ms. */
export function useSettled<T>(value: T, ms: number): T {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const timer = window.setTimeout(() => setSettled(value), ms);
    return () => window.clearTimeout(timer);
  }, [value, ms]);
  return settled;
}
