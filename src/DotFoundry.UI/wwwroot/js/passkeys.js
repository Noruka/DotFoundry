// Passkeys (WebAuthn): the server's options JSON goes to navigator.credentials and the browser's answer comes back as
// JSON for the server to check (AccountPasskeys). Cancelling, or a browser without passkeys, returns null.
window.dotfoundryPasskeys = (function () {
  const toBytes = (value) => {
    const text = value.replace(/-/g, '+').replace(/_/g, '/');
    const binary = atob(text + '='.repeat((4 - text.length % 4) % 4));
    return Uint8Array.from(binary, c => c.charCodeAt(0)).buffer;
  };
  const toText = (buffer) => {
    if (!buffer) return null;
    let binary = '';
    for (const b of new Uint8Array(buffer)) binary += String.fromCharCode(b);
    return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  };
  const credentials = (list) => (list || []).map(c => ({ ...c, id: toBytes(c.id) }));

  const creationOptions = (json) => {
    const o = JSON.parse(json);
    if (PublicKeyCredential.parseCreationOptionsFromJSON) return PublicKeyCredential.parseCreationOptionsFromJSON(o);
    return { ...o, challenge: toBytes(o.challenge), user: { ...o.user, id: toBytes(o.user.id) }, excludeCredentials: credentials(o.excludeCredentials) };
  };
  const requestOptions = (json) => {
    const o = JSON.parse(json);
    if (PublicKeyCredential.parseRequestOptionsFromJSON) return PublicKeyCredential.parseRequestOptionsFromJSON(o);
    return { ...o, challenge: toBytes(o.challenge), allowCredentials: credentials(o.allowCredentials) };
  };

  const serialize = (credential) => {
    if (typeof credential.toJSON === 'function') return JSON.stringify(credential.toJSON());
    const r = credential.response;
    const response = { clientDataJSON: toText(r.clientDataJSON) };
    if (r.attestationObject) {
      response.attestationObject = toText(r.attestationObject);
      response.transports = typeof r.getTransports === 'function' ? r.getTransports() : [];
    } else {
      response.authenticatorData = toText(r.authenticatorData);
      response.signature = toText(r.signature);
      response.userHandle = toText(r.userHandle);
    }
    return JSON.stringify({
      id: credential.id, rawId: toText(credential.rawId), type: credential.type,
      authenticatorAttachment: credential.authenticatorAttachment || null,
      clientExtensionResults: credential.getClientExtensionResults ? credential.getClientExtensionResults() : {},
      response,
    });
  };

  const run = async (call) => {
    try {
      const credential = await call();
      return credential ? serialize(credential) : null;
    } catch (e) {
      // NotAllowedError: the person cancelled or the time ran out.
      if (e && e.name === 'NotAllowedError') return null;
      throw e;
    }
  };

  return {
    supported: () => typeof window.PublicKeyCredential === 'function' && !!navigator.credentials,
    create: (json) => run(() => navigator.credentials.create({ publicKey: creationOptions(json) })),
    get: (json) => run(() => navigator.credentials.get({ publicKey: requestOptions(json) })),
  };
})();
