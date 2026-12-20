import { createInterface } from "node:readline";
import { asObject, isObject, parseJson } from "@pinmeld/json";

/**
 * Just enough of the Model Context Protocol (https://modelcontextprotocol.io) for a local server with tools, over stdio:
 * JSON-RPC 2.0, one message per line. Claude Code starts the server, says hello (initialize), lists the tools and calls
 * them. Written here rather than taking the SDK, which brings a web framework this server has no use for.
 * Unit-tested: test/mcp.test.ts.
 */

export type Content = { type: "text"; text: string } | { type: "image"; data: string; mimeType: string };

/** What a tool is given besides its arguments. */
export interface ToolContext {
  /** Fires when the client cancels the call (the person interrupted it): stop, keeping what matters. */
  signal: AbortSignal;
  /** Tells the client how a long call is going (MCP progress notifications, when the client asked for them). */
  progress(message: string): void;
}

export interface Tool {
  name: string;
  description: string;
  /** JSON Schema for the arguments. */
  inputSchema: { type: "object"; properties: Record<string, unknown>; required?: string[] };
  /** Read-only tools only look; the others change something (in the browser or on the Pinmeld server). */
  readOnly?: boolean;
  run(args: Record<string, unknown>, context: ToolContext): Promise<Content[]>;
}

interface Message {
  jsonrpc: "2.0";
  id?: string | number | null;
  method?: string;
  params?: Record<string, unknown>;
}

/** Anything else (null, a batch, parameters in a list) would break the server while it answers. */
const isMessage = (value: unknown): value is Message =>
  isObject(value) &&
  (value.params === undefined || isObject(value.params)) &&
  (value.method === undefined || typeof value.method === "string") &&
  (value.id === undefined || value.id === null || typeof value.id === "string" || typeof value.id === "number");

/** Protocol versions this server speaks, newest first. */
const VERSIONS = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

const INVALID_REQUEST = -32600;
const METHOD_NOT_FOUND = -32601;
const INVALID_PARAMS = -32602;
const PARSE_ERROR = -32700;

export class McpServer {
  readonly #tools: Map<string, Tool>;
  readonly #info: { name: string; version: string };
  readonly #instructions: string;
  /** Calls under way, by request id, to cancel them. */
  readonly #running = new Map<string | number, AbortController>();

  constructor(info: { name: string; version: string }, instructions: string, tools: Tool[]) {
    this.#info = info;
    this.#instructions = instructions;
    this.#tools = new Map(tools.map((t) => [t.name, t]));
  }

  /**
   * Answers one message; null for notifications, which get no answer, and for calls the client cancelled. `notify`
   * sends notifications to the client while a call runs (progress).
   */
  async handle(message: Message, notify: (notification: object) => void = () => undefined): Promise<object | null> {
    if (message.id === undefined || message.id === null) {
      if (message.method === "notifications/cancelled") {
        const id = message.params?.requestId;
        if (typeof id === "string" || typeof id === "number")
          this.#running.get(id)?.abort(new Error(String(message.params?.reason ?? "Cancelled.")));
      }
      return null;
    }
    const id = message.id;
    const ok = (result: object) => ({ jsonrpc: "2.0", id: message.id, result });
    const fail = (code: number, text: string) => ({ jsonrpc: "2.0", id: message.id, error: { code, message: text } });
    switch (message.method) {
      case "initialize": {
        const asked = String(message.params?.protocolVersion ?? "");
        return ok({
          protocolVersion: VERSIONS.includes(asked) ? asked : VERSIONS[0],
          capabilities: { tools: {} },
          serverInfo: this.#info,
          instructions: this.#instructions,
        });
      }
      case "ping":
        return ok({});
      case "tools/list":
        return ok({
          tools: [...this.#tools.values()].map((t) => ({
            name: t.name,
            description: t.description,
            inputSchema: t.inputSchema,
            annotations: { readOnlyHint: t.readOnly === true },
          })),
        });
      case "tools/call": {
        const tool = this.#tools.get(String(message.params?.name ?? ""));
        if (!tool) return fail(INVALID_PARAMS, `Unknown tool: ${String(message.params?.name)}`);
        const args = asObject(message.params?.arguments);
        const token = asObject(message.params?._meta).progressToken;
        let step = 0;
        const progress = (text: string) => {
          if (typeof token !== "string" && typeof token !== "number") return;
          step++;
          notify({
            jsonrpc: "2.0",
            method: "notifications/progress",
            params: { progressToken: token, progress: step, message: text },
          });
        };
        const controller = new AbortController();
        this.#running.set(id, controller);
        try {
          const content = await tool.run(args, { signal: controller.signal, progress });
          return controller.signal.aborted ? null : ok({ content });
        } catch (error) {
          // The client has given up on a cancelled call: it gets no answer.
          if (controller.signal.aborted) return null;
          // A tool that fails tells the model why, so it can try something else.
          return ok({ content: [{ type: "text", text: errorText(error) }], isError: true });
        } finally {
          this.#running.delete(id);
        }
      }
      default:
        return fail(METHOD_NOT_FOUND, `Unknown method: ${String(message.method)}`);
    }
  }

  /** Serves on stdin and stdout until stdin closes. Logs go to stderr, which Claude Code keeps out of the protocol. */
  serve(input: NodeJS.ReadableStream = process.stdin, output: NodeJS.WritableStream = process.stdout): Promise<void> {
    const write = (reply: object) => output.write(`${JSON.stringify(reply)}\n`);
    const lines = createInterface({ input, crlfDelay: Number.POSITIVE_INFINITY });
    const pending = new Set<Promise<void>>();
    lines.on("line", (line) => {
      if (!line.trim()) return;
      const message = parseJson(line);
      if (message === undefined) {
        write({ jsonrpc: "2.0", id: null, error: { code: PARSE_ERROR, message: "Not JSON." } });
        return;
      }
      if (!isMessage(message)) {
        write({ jsonrpc: "2.0", id: null, error: { code: INVALID_REQUEST, message: "Not a JSON-RPC message." } });
        return;
      }
      // Tools can take a while (a page loading, sign-in): keep answering other messages meanwhile.
      const work = this.handle(message, write).then((reply) => {
        if (reply) write(reply);
      });
      pending.add(work);
      void work.finally(() => pending.delete(work));
    });
    return new Promise((resolve) =>
      lines.on("close", () => {
        void Promise.all(pending).then(() => resolve());
      }),
    );
  }
}

export function errorText(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}

export const text = (value: string): Content => ({ type: "text", text: value });
export const image = (bytes: Buffer, mimeType = "image/jpeg"): Content => ({
  type: "image",
  data: bytes.toString("base64"),
  mimeType,
});
