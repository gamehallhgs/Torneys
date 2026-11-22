namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Página de TESTE, só em Development (/dev/passkeys): permite registar e usar uma passkey a sério no browser antes de
/// existir o painel (fase 11). Mesma origem que a API (http://localhost:8080), por isso o cookie e a guarda de Origin
/// funcionam como no painel. Nunca é registada fora de Development.
/// </summary>
public static class DevPasskeyPage
{
    public static void MapDevPasskeyPage(this WebApplication app)
    {
        app.MapGet("/dev/passkeys", (HttpContext ctx) =>
        {
            // O CSP global é «default-src 'none'»; esta página de desenvolvimento precisa do seu próprio script.
            ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'";
            return Results.Content(Html, "text/html; charset=utf-8");
        }).AllowAnonymous();
    }

    private const string Html = """
<!doctype html><html lang="pt"><meta charset="utf-8"><title>Teste de passkeys (desenvolvimento)</title>
<style>body{font:15px system-ui;max-width:720px;margin:2rem auto;padding:0 1rem}button{margin:.25rem .25rem .25rem 0;padding:.5rem .8rem}
input{padding:.4rem;margin:.2rem 0;width:100%;box-sizing:border-box}pre{background:#111;color:#cfc;padding:1rem;overflow:auto;white-space:pre-wrap}</style>
<h2>Teste de passkeys (só desenvolvimento)</h2>
<p>1) Inicia sessão (palavra-passe). 2) Regista a passkey ou usa-a. Abre as DevTools &rarr; «WebAuthn» para criar um autenticador virtual, ou usa o Windows Hello / o telemóvel.</p>
<input id="email" placeholder="email do staff"><input id="pw" type="password" placeholder="palavra-passe">
<button onclick="login()">1. Iniciar sessão</button><br>
<input id="label" placeholder="nome da passkey (ex.: Portátil)" value="Portátil">
<button onclick="registar()">2a. Registar passkey</button>
<button onclick="entrar()">2b. Entrar com a passkey</button>
<button onclick="estado()">Ver estado MFA</button>
<pre id="out">pronto</pre>
<script>
let csrf = '';
const out = (x) => document.getElementById('out').textContent = typeof x === 'string' ? x : JSON.stringify(x, null, 2);
const enc = (b) => btoa(String.fromCharCode(...new Uint8Array(b))).replace(/\+/g,'-').replace(/\//g,'_').replace(/=+$/,'');
const dec = (s) => Uint8Array.from(atob(s.replace(/-/g,'+').replace(/_/g,'/')), c => c.charCodeAt(0));
async function api(path, body) {
  const res = await fetch('/api/v1/staff' + path, {
    method: body === undefined ? 'GET' : 'POST', credentials: 'same-origin',
    headers: {'Content-Type': 'application/json', 'X-CSRF-Token': csrf},
    body: body === undefined ? undefined : JSON.stringify(body)});
  const text = await res.text();
  let json; try { json = JSON.parse(text); } catch { json = text; }
  return {status: res.status, json};
}
async function login() {
  const r = await api('/login', {email: email.value, password: pw.value});
  if (r.json && r.json.csrfToken) csrf = r.json.csrfToken;
  out(r);
}
async function estado() { out(await api('/mfa/status')); }
async function registar() {
  const o = await api('/mfa/passkey/register/options', {});
  if (o.status !== 200) return out(o);
  const pk = o.json;
  pk.challenge = dec(pk.challenge); pk.user.id = dec(pk.user.id);
  (pk.excludeCredentials || []).forEach(c => c.id = dec(c.id));
  let cred;
  try { cred = await navigator.credentials.create({publicKey: pk}); } catch (e) { return out('O browser recusou: ' + e); }
  const credential = {id: cred.id, rawId: enc(cred.rawId), type: cred.type,
    extensions: cred.getClientExtensionResults(),
    response: {attestationObject: enc(cred.response.attestationObject), clientDataJSON: enc(cred.response.clientDataJSON),
               transports: cred.response.getTransports ? cred.response.getTransports() : []}};
  out(await api('/mfa/passkey/register/finish', {label: label.value, credential}));
}
async function entrar() {
  const o = await api('/mfa/passkey/options', {});
  if (o.status !== 200) return out(o);
  const pk = o.json;
  pk.challenge = dec(pk.challenge);
  (pk.allowCredentials || []).forEach(c => c.id = dec(c.id));
  let cred;
  try { cred = await navigator.credentials.get({publicKey: pk}); } catch (e) { return out('O browser recusou: ' + e); }
  const credential = {id: cred.id, rawId: enc(cred.rawId), type: cred.type, extensions: cred.getClientExtensionResults(),
    response: {authenticatorData: enc(cred.response.authenticatorData), clientDataJSON: enc(cred.response.clientDataJSON),
               signature: enc(cred.response.signature), userHandle: cred.response.userHandle ? enc(cred.response.userHandle) : null}};
  out(await api('/mfa/passkey/verify', {credential}));
}
</script></html>
""";
}
