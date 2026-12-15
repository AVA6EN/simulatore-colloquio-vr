// Chiamate all'API locale. Ogni errore diventa un messaggio leggibile (campo "errore" del server).

export class ApiError extends Error {
  constructor(message, status, body) {
    super(message);
    this.status = status;
    this.body = body;
  }
}

export async function api(path, { method = "GET", body, raw } = {}) {
  const options = { method, headers: {} };
  if (body instanceof FormData || body instanceof Blob) options.body = body;
  else if (body !== undefined) {
    options.body = JSON.stringify(body);
    options.headers["Content-Type"] = "application/json";
  }
  if (body instanceof Blob && body.type) options.headers["Content-Type"] = body.type;

  let response;
  try {
    response = await fetch("/api" + path, options);
  } catch {
    throw new ApiError("La dashboard non risponde: è ancora in esecuzione nel terminale?", 0);
  }
  if (raw && response.ok) return response;
  const type = response.headers.get("Content-Type") || "";
  const data = type.includes("json") ? await response.json().catch(() => null) : null;
  if (!response.ok) throw new ApiError(data?.errore || `Errore ${response.status}.`, response.status, data);
  return data;
}
