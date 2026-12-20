const CACHE_MS = 5 * 60 * 1000;

/** A value fetched at most every CACHE_MS. */
export class Cached<T> {
  #entry: { at: number; value: T } | null = null;
  readonly #load: () => Promise<T>;

  constructor(load: () => Promise<T>) {
    this.#load = load;
  }

  async get(): Promise<T> {
    if (!this.#entry || Date.now() - this.#entry.at > CACHE_MS)
      this.#entry = { at: Date.now(), value: await this.#load() };
    return this.#entry.value;
  }

  /** The value if it's loaded, to update in place. */
  peek(): T | null {
    return this.#entry?.value ?? null;
  }

  clear(): void {
    this.#entry = null;
  }
}
