import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { Field, FieldDescription, FieldGroup, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { useQuery } from "@tanstack/react-query";
import { type FormEvent, useEffect, useState } from "react";
import { ErrorText, Loading, SectionTitle } from "@/components/Layout";
import { api } from "@/lib/api";
import { queries } from "@/lib/queries";
import { useAction } from "@/lib/query";

const PRESETS = [
  { label: "Ollama", baseUrl: "http://ollama:11434/v1", model: "qwen3:14b" },
  { label: "vLLM", baseUrl: "http://vllm:8000/v1", model: "" },
  { label: "LM Studio", baseUrl: "http://lmstudio:1234/v1", model: "" },
] as const;

/**
 * Instance administrators pick an AI model on the server (any OpenAI-compatible chat API), offered to everyone for
 * Improve and the chat when they don't run a model or Claude Code on their own computer.
 */
export function AssistantSection() {
  const current = useQuery(queries.admin.assistant());
  const [enabled, setEnabled] = useState(false);
  const [baseUrl, setBaseUrl] = useState("");
  const [model, setModel] = useState("");
  // Null keeps the saved key; a value replaces it; empty (with "remove") deletes it.
  const [apiKey, setApiKey] = useState<string | null>(null);
  const [check, setCheck] = useState<{ ok: boolean; message: string } | null>(null);
  const [saved, setSaved] = useState(false);
  const action = useAction();

  useEffect(() => {
    if (!current.data) return;
    setEnabled(current.data.enabled);
    setBaseUrl(current.data.baseUrl);
    setModel(current.data.model);
    setApiKey(null);
  }, [current.data]);

  const body = () => ({ enabled, baseUrl, model, apiKey });
  const changed = () => {
    setSaved(false);
    setCheck(null);
  };
  const save = async (e: FormEvent) => {
    e.preventDefault();
    changed();
    const r = await action.run(() => api.put("/api/admin/assistant", { body: body() }));
    setSaved(r.ok);
  };
  const test = async () => {
    changed();
    const r = await action.run(() => api.post("/api/admin/assistant/check", { body: body() }));
    if (r.ok) setCheck(r.value);
  };

  if (!current.data) {
    return (
      <>
        <SectionTitle>AI model</SectionTitle>
        {current.error ? <ErrorText error={current.error} /> : <Loading />}
      </>
    );
  }
  const data = current.data;
  return (
    <>
      <SectionTitle>AI model</SectionTitle>
      <form className="max-w-xl" onSubmit={save}>
        <FieldGroup className="gap-5">
          <p className="text-sm text-muted-foreground">
            A model on a server you run, offered to everyone for Improve and the AI chat. People who run Claude Code or
            a model on their own computer can still pick that instead. Any server with an OpenAI-compatible chat API
            works: Ollama, vLLM, LM Studio, llama.cpp or a hosted API. The model only rewrites drafts and answers
            questions; it can't change anything itself.
          </p>
          <div className="flex flex-wrap items-center gap-2 text-sm">
            {data.enabled && data.name ? (
              <Badge variant="secondary">On: {data.name}</Badge>
            ) : (
              <Badge variant="outline">Off</Badge>
            )}
            {data.fromConfiguration && (
              <span className="text-muted-foreground">From the server's configuration (Pinmeld__Assistant__*).</span>
            )}
          </div>
          {data.needsKey && (
            <p role="alert" className="text-sm text-destructive">
              The saved API key can't be read on this server any more (its keys changed). Enter it again.
            </p>
          )}
          <div className="flex items-start gap-3">
            <Checkbox
              id="assistant-enabled"
              className="mt-0.5"
              checked={enabled}
              onCheckedChange={(c) => {
                setEnabled(c === true);
                changed();
              }}
            />
            <label htmlFor="assistant-enabled" className="cursor-pointer text-sm font-medium">
              Offer this model to everyone
            </label>
          </div>
          <div className="flex flex-wrap items-center gap-2 text-sm">
            <span className="text-muted-foreground">Start from:</span>
            {PRESETS.map((p) => (
              <Button
                key={p.label}
                type="button"
                variant="outline"
                size="sm"
                onClick={() => {
                  setBaseUrl(p.baseUrl);
                  if (p.model && !model) setModel(p.model);
                  changed();
                }}
              >
                {p.label}
              </Button>
            ))}
          </div>
          <Field>
            <FieldLabel htmlFor="assistant-url">Address</FieldLabel>
            <Input
              id="assistant-url"
              value={baseUrl}
              placeholder="http://ollama:11434/v1"
              spellCheck={false}
              onChange={(e) => {
                setBaseUrl(e.target.value);
                changed();
              }}
            />
            <FieldDescription>
              The API's root, the part before /chat/completions, as this server reaches it.
            </FieldDescription>
          </Field>
          <Field>
            <FieldLabel htmlFor="assistant-model">Model</FieldLabel>
            <Input
              id="assistant-model"
              value={model}
              placeholder="qwen3:14b"
              spellCheck={false}
              onChange={(e) => {
                setModel(e.target.value);
                changed();
              }}
            />
          </Field>
          <Field>
            <FieldLabel htmlFor="assistant-key">API key</FieldLabel>
            <Input
              id="assistant-key"
              type="password"
              autoComplete="off"
              value={apiKey ?? ""}
              placeholder={data.hasKey ? "Saved (leave empty to keep it)" : "Only if the model's server needs one"}
              onChange={(e) => {
                setApiKey(e.target.value || null);
                changed();
              }}
            />
            <FieldDescription>
              Kept encrypted and never shown again.
              {data.hasKey && apiKey === null && (
                <>
                  {" "}
                  <Button
                    type="button"
                    variant="link"
                    size="sm"
                    className="h-auto px-0"
                    onClick={() => {
                      setApiKey("");
                      changed();
                    }}
                  >
                    Remove the saved key
                  </Button>
                </>
              )}
              {apiKey === "" && " The saved key will be removed when you save."}
            </FieldDescription>
          </Field>
          <div className="flex flex-wrap items-center gap-3">
            <Button type="submit" disabled={action.pending}>
              Save
            </Button>
            <Button type="button" variant="outline" disabled={action.pending || !baseUrl || !model} onClick={test}>
              Check it answers
            </Button>
            {saved && <span className="text-sm text-muted-foreground">Saved.</span>}
            {check && (
              <span className={check.ok ? "text-sm text-muted-foreground" : "text-sm text-destructive"}>
                {check.ok ? `Answered: ${check.message} ✓` : check.message}
              </span>
            )}
          </div>
          <p className="text-xs text-muted-foreground">
            Each person may ask for {data.turnsPerHour} rewrites and chat turns an hour
            (Pinmeld__Assistant__TurnsPerHour).
          </p>
          <ErrorText error={action.error} />
        </FieldGroup>
      </form>
    </>
  );
}
