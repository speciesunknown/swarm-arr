// Talking to swarm-arr ui's /graphql, and writing the queries a grid needs from what the schema says about a structure.

export type Field = { slug: string; name: string; field: string; type: string; target: string | null; required: boolean };
export type Structure = { slug: string; name: string; description: string | null; field: string; type: string; displayField: string | null; records: number; fields: Field[] };
export type Memory = { name: string; description: string | null; field: string; structures: Structure[] };
export type Agent = { agent: number; brain: string; model: string; state: string; status: string | null; started: string; lastActive: string | null; shared: string[]; memories: Memory[] };

/** A record as a grid gets it: its own fields by GraphQL name, and a reference as {id, label}, or a list of them. */
export type Row = Record<string, unknown> & { id: number; label: string | null };
export type Link = { id: number; label: string | null };
export type Page = { total: number; records: Row[] };

export class GraphQLError extends Error {}

export async function ask<T>(query: string, variables: Record<string, unknown> = {}): Promise<T> {
  const response = await fetch("/graphql", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ query, variables }) });
  const text = await response.text();
  let answer: { data?: T; errors?: { message: string }[] };
  try {
    answer = JSON.parse(text);
  } catch {
    throw new GraphQLError(text || `${response.status} ${response.statusText}`);
  }
  if (answer.errors?.length) throw new GraphQLError(answer.errors.map((e) => e.message).join("; "));
  return answer.data as T;
}

const MEMORY = "name description field structures { slug name description field type displayField records fields { slug name field type target required } }";

export const AGENTS = `query Agents($all: Boolean) { agents(all: $all) { agent brain model state status started lastActive shared memories { ${MEMORY} } } }`;
export const MEMORIES = `query Memories { memories { ${MEMORY} } }`;

/** What to ask for of each record: every field, with a reference as its id and label. */
export function selection(structure: Structure): string {
  const fields = structure.fields.map((f) => (f.target ? `${f.field} { id label }` : f.field));
  return ["id", "label", "version", "updated", "updatedBy", ...fields].join(" ");
}

/** The query for one page of a structure's records. */
export function pageQuery(memory: Memory, structure: Structure): string {
  return `query Page($q: String, $where: [String!], $sort: String, $take: Int, $skip: Int) {
  ${memory.field} {
    ${structure.field}(q: $q, where: $where, sort: $sort, take: $take, skip: $skip) {
      total
      records { ${selection(structure)} }
    }
  }
}`;
}

export async function page(memory: Memory, structure: Structure, variables: { q?: string; where?: string[]; sort?: string; take: number; skip: number }): Promise<Page> {
  const data = await ask<Record<string, Record<string, Page>>>(pageQuery(memory, structure), variables);
  return data[memory.field][structure.field];
}

export async function record(memory: Memory, structure: Structure, id: number): Promise<Row | null> {
  const found = await page(memory, structure, { where: [`id=${id}`], take: 1, skip: 0 });
  return found.records[0] ?? null;
}
