// @vitest-environment node
import { describe, expect, it } from "vitest";
import { cookieKey, cookiesChangedOn, loginReason, siteOf } from "../src/logins";

describe("sites", () => {
  it("groups hosts by site, near enough", () => {
    expect(siteOf("app.staging.example.com")).toBe("example.com");
    expect(siteOf("support.example.com")).toBe("example.com");
    expect(siteOf("shop.example.co.uk")).toBe("example.co.uk");
    expect(siteOf("localhost")).toBe("localhost");
    expect(siteOf("127.0.0.1")).toBe("127.0.0.1");
  });
});

describe("login pages", () => {
  it("knows sign-in providers, login addresses and password fields", () => {
    expect(loginReason("https://acme.jumpcloud.com/userconsole/", false)).toMatch(/sign-in provider/);
    expect(loginReason("https://sso.jumpcloud.com/saml2/acme", false)).toMatch(/sign-in provider/);
    expect(loginReason("https://login.microsoftonline.com/x/oauth2", false)).toMatch(/sign-in provider/);
    expect(loginReason("https://staging.example.com/login?next=/admin", false)).toMatch("/login");
    expect(loginReason("https://staging.example.com/users/sign_in", false)).not.toBeNull();
    expect(loginReason("https://staging.example.com/oauth/authorize", false)).not.toBeNull();
    expect(loginReason("https://auth.example.com/", false)).toMatch("auth.example.com");
    expect(loginReason("https://staging.example.com/", true)).toBe("it has a password field");
  });

  it("leaves ordinary pages alone", () => {
    expect(loginReason("https://staging.example.com/admin/users", false)).toBeNull();
    expect(loginReason("https://staging.example.com/authors/42", false)).toBeNull();
    expect(loginReason("https://staging.example.com/blog/signing-documents", false)).toBeNull();
    expect(loginReason("not a url", false)).toBeNull();
  });
});

describe("cookies", () => {
  const cookie = (domain: string, value: string) => ({
    name: "sid",
    value,
    domain,
    path: "/",
    expires: -1,
    httpOnly: true,
    secure: false,
    sameSite: "Lax" as const,
  });

  it("notices a new or changed cookie on the site, not elsewhere", () => {
    const before = new Set([cookieKey(cookie("app.example.com", "old"))]);
    expect(cookiesChangedOn(before, [cookie("app.example.com", "old")], "example.com")).toBe(false);
    expect(cookiesChangedOn(before, [cookie("app.example.com", "new")], "example.com")).toBe(true);
    expect(cookiesChangedOn(before, [cookie(".example.com", "x")], "example.com")).toBe(true);
    expect(cookiesChangedOn(before, [cookie("acme.jumpcloud.com", "x")], "example.com")).toBe(false);
  });
});
