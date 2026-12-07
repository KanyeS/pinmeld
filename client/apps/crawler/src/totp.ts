import { createHmac } from "node:crypto";

/** A base32 secret (RFC 4648, as authenticator apps show them) as bytes; null when it isn't one. */
export function base32(secret: string): Buffer | null {
  const clean = secret.replace(/[\s=]/g, "").toUpperCase();
  if (!/^[A-Z2-7]+$/.test(clean)) return null;
  let bits = 0;
  let value = 0;
  const bytes: number[] = [];
  for (const char of clean) {
    value = (value << 5) | "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".indexOf(char);
    bits += 5;
    if (bits >= 8) {
      bytes.push((value >>> (bits - 8)) & 0xff);
      bits -= 8;
    }
  }
  return Buffer.from(bytes);
}

/** The 6-digit one-time code (TOTP, RFC 6238: SHA-1, 30-second steps) for `secret` at `at` milliseconds. */
export function totp(secret: string | Buffer, at: number = Date.now(), digits = 6): string {
  const key = typeof secret === "string" ? base32(secret) : secret;
  if (!key) throw new Error("The one-time code secret isn't base32.");
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(at / 1000 / 30)));
  const hash = createHmac("sha1", key).update(counter).digest();
  const offset = hash[hash.length - 1]! & 0x0f;
  const code = (hash.readUInt32BE(offset) & 0x7fffffff) % 10 ** digits;
  return code.toString().padStart(digits, "0");
}
