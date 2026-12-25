# Supabase setup

This repository is already connected to the owner's project. Follow these steps to use your own.

About 15 minutes. The app works without this, so do it only when you want accounts and sync.

1. **Create a project** at [supabase.com](https://supabase.com). A London region keeps data in the UK.
2. **Create the database.** Open **SQL Editor**, paste all of [`supabase/setup.sql`](../supabase/setup.sql) and press **Run**. It's safe to run again.
3. **Choose how sign-up works.** The simple way: in **Authentication > Sign In / Providers > Email**, turn **Confirm email** off. New accounts then work straight away with just an email and password. The catch is that people can sign up with an address that isn't theirs.

   To check addresses instead, keep it on, set the code length to 6, and paste `supabase/templates/confirmation.html` into *Confirm signup* and `recovery.html` into *Reset password* under **Authentication > Emails**. The app needs the `{{ .Token }}` code, not a link.
4. **Add an email sender (optional).** You only need one for email codes and **Forgot password**. Supabase's built-in sender only emails your own team, a few times an hour. Without one, nobody can reset a forgotten password in the app.
5. **Connect the app.** Copy the project URL and the **publishable** (anon) key into `src/Revision.App/appsettings.json`, then build again. This key is meant to be public. Never put the secret or service-role key in the app: it refuses to start if you do.
6. **Create your account first**, before sharing the app. The first account becomes the owner. Everyone else can sign up, revise and sync straight away, but free AI marking waits for your approval.

Accounts and sync now work. The steps below are only for AI marking.

## AI marking with Gemini

Your Gemini key stays on the server, so nobody needs their own. Everyone using it must be 18 or over. Google's terms ask for the paid plan when you share an app with other people in the UK, so the free plan is only for your own use.

1. Copy `.env.example` to `.env`, fill in `GEMINI_API_KEY`.
2. Send the settings to your project and deploy the function:

   ```powershell
   npx supabase secrets set --env-file .env
   npx supabase functions deploy ai-gateway
   ```

3. **Check that it's free.** Open [your Google projects](https://aistudio.google.com/projects) and make sure **Billing Tier** says Free. With billing on, Google charges for every request.
4. Run `update app_settings set ai_enabled = true;` in the SQL editor.
5. In the app, each person chooses **AI marking with my account** in Settings.

To switch Gemini off, set `ALLOW_GEMINI=false`, or run `update app_settings set allow_gemini = false;`. Either one is enough.

If you only want AI marking for yourself, you don't need any of this. Paste your key into the app's Settings instead.

## Approving people

The owner's account has an extra **Admin** page in the app. Nobody else sees it, and the server refuses its requests from anyone else.

- **Approve** or **Decline** each new account, or **Stop free AI** for one you approved. Their account and saved work carry on either way.
- Turn AI marking on or off for everyone.
- Turn off **New accounts wait for my approval** to let everyone in straight away.

If you set your project up before 26 December 2026, run `supabase/migrations/20261226000100_owner_approval.sql` once in the SQL editor. Accounts that already exist keep what they have.

## AI marking from your own PC instead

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

5. Run `update app_settings set ai_provider = 'openai_compatible';`. In the app, each person chooses **AI marking with my account** in Settings.

Marking only works while your PC, the model and the tunnel are running. Otherwise answers wait in a queue, and students can mark their own.

## Free limits

The app stays inside Gemini's free limit and shares it equally.

- **Total:** 450 requests a day and 12 a minute, for everyone together. Google no longer publishes the limit for this model. In December 2026 several independent checks found about 500 a day and 15 a minute. [Your own limit](https://aistudio.google.com/rate-limit) is shown in AI Studio.
- **Each person:** the total divided by the number of people who used the app in the last seven days.
- **Reset:** midnight Pacific time, the same as Google's. That's normally 8am in the UK.
- **If Google says the limit is reached sooner,** the app stops for everyone until the reset. Answers wait in a queue.

```sql
update app_settings set daily_free_requests = 450;  -- keep this below Google's daily limit
update app_settings set minute_free_requests = 12;  -- keep this below Google's limit per minute
update app_settings set ai_enabled = false;         -- switches AI marking off for everyone
```

A Gemini key pasted into the app's own Settings uses the same Google limit if it belongs to the same project.

## Things that are off on purpose

- **Payments** aren't in the app. The unfinished work is on a separate `paid-credit` branch.
