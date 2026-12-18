import type { PublicClientApplication } from '@azure/msal-browser';

export const hosted = import.meta.env.VITE_HOSTED === 'true';
const api = import.meta.env.VITE_REMOTE_API_BASE_URL;
const scopes = [`api://${import.meta.env.VITE_ENTRA_API_CLIENT_ID}/access_as_user`];
let auth: PublicClientApplication | undefined;

export async function signIn() {
  const { PublicClientApplication } = await import('@azure/msal-browser');
  auth = new PublicClientApplication({
    auth: {
      clientId: import.meta.env.VITE_ENTRA_SPA_CLIENT_ID,
      authority: `https://login.microsoftonline.com/${import.meta.env.VITE_ENTRA_TENANT_ID}`,
      redirectUri: window.location.origin,
      navigateToLoginRequestUrl: false,
    },
  });
  await auth.initialize();
  const result = await auth.handleRedirectPromise();
  const account = result?.account ?? auth.getActiveAccount();
  if (!account) {
    await auth.loginRedirect({ scopes });
    return false;
  }
  auth.setActiveAccount(account);
  return true;
}

export function signOut() {
  return auth?.logoutRedirect();
}

export async function apiFetch(url: string | URL, init?: RequestInit) {
  if (!hosted) return fetch(url, init);
  const target = new URL(url, window.location.origin);
  const expected = new URL(api);
  if (!auth || expected.protocol !== 'https:' || target.origin !== expected.origin ||
      !target.pathname.startsWith('/api/')) {
    throw new Error('Hosted requests must use the configured HTTPS API.');
  }
  const { InteractionRequiredAuthError } = await import('@azure/msal-browser');
  const token = await auth.acquireTokenSilent({ scopes }).catch(async (error: unknown) => {
    if (error instanceof InteractionRequiredAuthError) await auth?.acquireTokenRedirect({ scopes });
    throw error;
  });
  const headers = new Headers(init?.headers);
  headers.set('Authorization', `Bearer ${token.accessToken}`);
  return fetch(target, { ...init, headers, redirect: 'error' });
}
