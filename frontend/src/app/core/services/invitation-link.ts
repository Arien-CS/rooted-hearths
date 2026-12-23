const tokenPattern = /^[A-Za-z0-9_-]{43}$/;

export function isInvitationToken(token: string): boolean {
  return token.length === 43 && tokenPattern.test(token);
}

export function buildInvitationLink(token: string, baseUri: string): string {
  const url = new URL('invite', baseUri);
  url.hash = new URLSearchParams({ token }).toString();
  return url.href;
}

export function parseInvitationFragment(fragment: string): string | null {
  const parameters = new URLSearchParams(fragment);
  const values = parameters.getAll('token');
  let count = 0;
  parameters.forEach(() => count++);
  return count === 1 && values.length === 1 && isInvitationToken(values[0])
    ? values[0] : null;
}
