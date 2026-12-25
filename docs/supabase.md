# Supabase setup

This repository is already connected to the owner's project. Follow these steps to use your own.

About 15 minutes. The app works without this, so do it only when you want accounts and sync.

1. **Create a project** at [supabase.com](https://supabase.com). A London region keeps data in the UK.
2. **Create the database.** Open **SQL Editor**, paste all of [`supabase/setup.sql`](../supabase/setup.sql) and press **Run**. It's safe to run again.
3. **Choose how sign-up works.** The simple way: in **Authentication > Sign In / Providers > Email**, turn **Confirm email** off. New accounts then work straight away with just an email and password. The catch is that people can sign up with an address that isn't theirs.

   To check addresses instead, keep it on, set the code length to 6, and paste `supabase/templates/confirmation.html` into *Confirm signup* and `recovery.html` into *Reset password* under **Authentication > Emails**. The app needs the `{{ .Token }}` code, not a link.
4. **Add an email sender (optional).** You only need one for email codes and **Forgot password**. Supabase's built-in sender only emails your own team, a few times an hour. Without one, nobody can reset a forgotten password in the app.
5. **Connect the app.** Copy the project URL and the **publishable** (anon) key into `src/Revision.App/appsettings.json`, then build again. This key is meant to be public. Never put the secret or service-role key in the app: it refuses to start if you do.
6. **Create your account first**, before sharing the app. The first account becomes the group owner. Approve friends in the app under **Account** to give them free requests.

Accounts and sync now work. The steps below are only for shared AI marking.

## Shared AI marking with Gemini

Your Gemini key stays on the server, so nobody needs their own. Everyone must be 18 or over. Google requires the paid plan when you share an app with other people in the UK.

1. Copy `.env.example` to `.env`, fill in `GEMINI_API_KEY`, and check the two prices.
2. Send the settings to your project and deploy the function:

   ```powershell
   npx supabase secrets set --env-file .env
   npx supabase functions deploy ai-gateway
   ```

3. In the app, open **Account**, set the daily budget and turn on the shared AI. Each person then chooses **The group's AI service** in Settings.

To switch Gemini off, set `ALLOW_GEMINI=false`, or run `update app_settings set allow_gemini = false;`. Either one is enough.

If you only want AI marking for yourself, you don't need any of this. Paste your key into the app's Settings instead.

## Shared AI marking from your own PC

The server never talks to a model directly on your network. It goes through a small gateway that checks a secret key.

1. Install a model, for example with Ollama: `ollama pull <model>`. Check that the model's licence suits your use.
2. Start the gateway with a long random key:

   ```powershell
   $env:REVISE_GATEWAY_KEY = python -c "import secrets; print(secrets.token_hex(32))"
   python tools/model-gateway/gateway.py --model <model>
   ```

3. Publish `http://127.0.0.1:8787` through an https tunnel, such as Cloudflare Tunnel. Never open the model's own port to the internet.
4. Deploy the server function and its secrets with the Supabase CLI:

   ```powershell
   npx supabase login
   npx supabase link --project-ref <your-project-ref>
   npx supabase secrets set AI_BASE_URL=https://<your-tunnel>/v1 AI_MODEL=<model> AI_API_KEY=<gateway key>
   npx supabase functions deploy ai-gateway
   ```

5. In the app, open **Account**, set the daily budget and turn on the shared AI. Each student then chooses **The group's AI service** in Settings.

Marking only works while your PC, the model and the tunnel are running. Otherwise answers wait in a queue, and students can mark their own.

## The daily allowance

The budget is split equally between approved members at midnight UK time. Any remainder rotates, so 500 requests between six people gives 84, 84, 83, 83, 83, 83 on day one and evens out over three days. Failed calls and repeats of the same request cost nothing.

## Who can use the AI

| Account | Free requests | Own paid credit |
| --- | --- | --- |
| Approved by you | Yes, an equal share | Yes, after their free requests |
| Not approved | None | Yes |
| Removed by you | None | No |

Anyone with the app can create an account. Until you approve them, they pay for all their AI use. Turning off **Let the group use the shared AI** stops it for everyone. If you remove someone who still has credit, refund it first.

## Paid credit

Credit belongs to the person who paid. If someone gives you £20, only they can spend it.

1. Take the payment yourself, for example by bank transfer.
2. In the app, open **Account > Add credit someone has paid for**. Choose the person and enter the amount and a reference. The same reference can't be used twice.
3. They tick **Spend my own credit on AI requests** under **Account**. Free requests are always used first.

- Each request takes its actual cost from that person's balance, worked out from `AI_PRICE_INPUT` and `AI_PRICE_OUTPUT`. Credit can't be spent until both are set.
- 5p is set aside while a request runs, so the last 5p of a balance can't be used. Failed requests cost nothing.
- Other members can't see the balance. You can, so you can manage it.
- To correct a mistake or record a refund, enter a negative amount.
- `monthly_limit_micropence` in `app_settings` limits what *you* spend on free requests. It never stops someone using credit they paid for.

Your Google bill is still one bill in your name. The app keeps track of whose money is whose.

## Things that are off on purpose

- **Online payments** are a sandbox only. No payment company is connected. You can still record money you receive yourself: see **Paid credit**.

## Sharing packs with your group

Only share material you wrote or have permission to share. Upload the `.revpack` to the private `packs` bucket, then add a row:

```sql
insert into resource_packs (id, version, title, course_key, path, sha256, bytes, licence, may_share)
values ('my-pack', '1.0.0', 'Our practice questions', 'edexcel-9ph0', 'my-pack.revpack', '<sha256>', <bytes>, 'Written by us', true);
```
