/** Where to go after signing in when no valid `returnUrl` was given. */
export const DEFAULT_DESTINATION = '/wallet';

/**
 * Restricts a post-login destination to a path within this app. A `returnUrl` of `https://evil.example` or
 * `//evil.example` would turn the sign-in and registration pages into an open redirect - a ready-made phishing
 * aid, since the link would carry the real site's address - so anything that is not a same-origin absolute path
 * falls back to the default. Backslashes are refused too: some browsers treat `/\evil.example` as `//evil.example`.
 */
export function safeReturnUrl(target: string | null | undefined): string {
  const isLocalPath =
    !!target && target.startsWith('/') && !target.startsWith('//') && !target.includes('\\') && !/[\u0000-\u001f]/.test(target);
  return isLocalPath ? target : DEFAULT_DESTINATION;
}
