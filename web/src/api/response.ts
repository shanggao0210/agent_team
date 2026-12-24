export async function readApiResponse(response: Response): Promise<unknown> {
  const text = await response.text();
  let data: unknown;
  if (text.trim()) {
    try {
      data = JSON.parse(text);
    } catch (error) {
      if (!(error instanceof SyntaxError)) throw error;
      if (response.ok) {
        throw new Error('The workspace returned an unreadable response. Refresh to check the latest data.');
      }
      // A proxy or sign-in page may return HTML instead of the API error format.
    }
  }
  if (response.ok) return data;
  if (data && typeof data === 'object') {
    if ('ok' in data && data.ok === false) return data;
    if ('error' in data && typeof data.error === 'string' && data.error) throw new Error(data.error);
  }
  if (response.status === 401 || response.status === 403) {
    throw new Error('Check your sign-in and access to this workspace.');
  }
  throw new Error(`The workspace request failed (HTTP ${response.status}). Check the connection and try again.`);
}
