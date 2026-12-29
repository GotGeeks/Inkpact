# Single sign-on

People can sign in with the identity provider you already run: Authentik, Authelia, Keycloak or another one that speaks OpenID Connect.

Inkpact has to be on [HTTPS](https.md), and the container has to reach the provider at the same address as your browser, with a certificate it trusts. One from Let's Encrypt is fine.

## 1. Make a client at the provider

They all ask for the redirect address. It is this, with your own address:

```text
https://notes.example.org/api/auth/oidc/callback
```

### Authentik

1. Applications → Create with provider, and choose OAuth2/OpenID.
2. Client type: Confidential. Redirect address: Strict, as above.
3. **Choose a signing key.** Without one, Inkpact refuses the login.

`Oidc__Authority` is `https://auth.example.org/application/o/inkpact/`, with the slug of your application at the end.

### Authelia

Add a client under `identity_providers.oidc.clients`:

```yaml
- client_id: inkpact
  client_name: Inkpact
  client_secret: '$pbkdf2-sha512$...' # the hash of the secret
  redirect_uris:
    - https://notes.example.org/api/auth/oidc/callback
  scopes: [openid]
  token_endpoint_auth_method: client_secret_post
  authorization_policy: two_factor
```

Authelia gets the hash of the secret, and Inkpact the secret itself. `Oidc__Authority` is the address of Authelia, `https://auth.example.org`.

### Keycloak

1. Clients → Create client, type OpenID Connect.
2. Turn Client authentication on, and leave Standard flow as the only flow.
3. The secret is on the Credentials tab.

`Oidc__Authority` is `https://auth.example.org/realms/<realm>`.

## 2. Tell Inkpact

Put the secret in `.env`:

```bash
OIDC_CLIENT_SECRET='the secret of the client'
```

And in `docker-compose.yml`, remove the `#` in front of these lines and fill them in:

```yaml
      Oidc__Authority: https://auth.example.org/application/o/inkpact/
      Oidc__ClientId: inkpact
      Oidc__ClientSecret: ${OIDC_CLIENT_SECRET:?Set OIDC_CLIENT_SECRET in .env}
      Oidc__Name: Authentik
```

After `docker compose up -d` the sign-in page has a button "Continue with Authentik". On Unraid, the settings are in the template, under the advanced ones.

## 3. Link your account

Do this once: sign in with your password, go to **Settings → Account**, and choose **Link with Authentik** (or whatever name you gave it). From then on the button signs you in.

Everyone with an account does this for themselves. Inkpact never links by email address, because someone who can choose their own address at the provider could then take over an account.

**Someone new** still needs [an invite](sharing.md#invite-someone). On its page they can continue with the provider instead of choosing a password.

## Without passwords

As long as passwords work, someone who has yours gets past the second step of your provider. Set `Auth__PasswordLogin` to `'false'`, and the provider is the only way in.

> [!IMPORTANT]
> Link the administrator's account first. If you are locked out after all, set it back to `'true'` and restart: then passwords work again.

## Good to know

- **Someone you remove at the provider stays signed in to Inkpact,** for up to 30 days after they last used it. [Block](administration.md#keep-someone-out) them here too.
- **With another provider or another address of it, everyone links again.** In Authentik that includes another slug. Make sure that passwords work before you change it.
- **Signing out of Inkpact** does not sign you out at the provider.

## When it does not work

An error on the page of the provider itself is nearly always the redirect address. For the rest, the log of Inkpact has the reason:

| In the log | What to look at |
| --- | --- |
| `provider_unreachable`, `provider_timeout` | The container cannot reach the provider at that address, or does not trust its certificate |
| `provider_error invalid_client`, or with Keycloak `invalid_request` | The client ID or the secret is wrong, or Authelia's client has no `client_secret_post` |
| Something that starts with `signature_` | In Authentik, no signing key is chosen |
| `issuer_invalid` | `Oidc__Authority` is not the address that the provider gives itself |
| `token_expired_or_clock_wrong` | The clocks of the two servers differ |
| `browser_unknown` | The proxy does not say that the browser uses [HTTPS](https.md), or the browser blocks cookies |
