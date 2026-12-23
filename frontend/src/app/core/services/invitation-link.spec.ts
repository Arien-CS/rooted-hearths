import { buildInvitationLink, parseInvitationFragment } from './invitation-link';

describe('invitation links', () => {
  const token = 'A'.repeat(43);
  it('uses the app base path and keeps the token out of path and query', () => {
    const link = new URL(buildInvitationLink(token, 'https://example.test/home/'));
    expect(link.pathname).toBe('/home/invite');
    expect(link.search).toBe('');
    expect(parseInvitationFragment(link.hash.slice(1))).toBe(token);
  });
  it('rejects malformed, missing, duplicate and unexpected parameters', () => {
    for (const fragment of ['', 'token=short', 'token=' + token + '&token=' + token,
      'token=' + token + '&extra=1', 'token=' + '!'.repeat(43)]) {
      expect(parseInvitationFragment(fragment)).toBeNull();
    }
  });
});
