# ChatStream backend

This is the newer Flask and Socket.IO backend. Copy the populated `.env` from
`../HairAppBackend/` into this directory, or set the values from `.env.example`
in the deployment environment. Never commit `.env`; if used on a server,
restrict it and credential files to the service account. For local
Firebase Admin access, `GOOGLE_APPLICATION_CREDENTIALS` must point to a
replacement service-account JSON file outside both repositories.

The previously embedded credentials and tracked TLS private key must be
treated as exposed and rotated with their providers. The obsolete private key
was removed from the checkout, but remains in Git history; coordinate history
cleanup separately. The active Firebase service-account JSON is stored outside
the repositories; each service's environment must reference its private path.
Review and rotate the Firebase service-account key and backend-user password,
Google OAuth client secrets (including the website's web client), Stripe
secret key, SMTP app password, and the tracked TLS private key/certificate.
Rotate any webhook signing secret that was also exposed. Public Firebase API
keys and OAuth client IDs are identifiers, not replacements for these secrets.

Create a Python environment for the host architecture and install
`requirements.txt`. The older pinned Socket.IO/Engine.IO versions do not
support the client's Engine.IO 4 protocol. The existing Socket.IO service
configuration uses a single Gunicorn worker; online-user state is currently
held in that process.
The Gunicorn and Stripe versions in `requirements.txt` are pinned: Gunicorn 27
removed the eventlet worker used by the current service configuration.

For the current AWS instance, nginx terminates HTTPS and forwards WebSocket
upgrades to a single Gunicorn worker bound to `127.0.0.1:5002`. The
`flasksocketio.service` systemd drop-in points to a separate release directory;
editing the older checkout does not update the running service. Its `.env`
is linked from that checkout and is not included in the release files.
Keep port 5002 closed in the AWS security group as well as binding it locally.

Run isolated tests with `python -m unittest discover -s tests`. They mock
Firebase and Stripe and do not contact providers.

The Firebase email/password backend identity must be a dedicated account,
not the administrator or a customer. Startup rejects the administrator's UID.
Use that dedicated identity in the website environment as well, and configure
its UID as `backend_user` before publishing the proposed database rules.

The Apple sign-in and refresh endpoints reply with `400` for missing tokens,
`401` for rejected credentials, and `502` when Firebase is unavailable or
returns incomplete credentials. Successful token responses are not cacheable.

## Administrator security

The client requires the `/accounts/role` endpoint on the deployed backend.
An HTTP 404 from that endpoint means the server release is outdated, not that
Google sign-in failed. After deploying this endpoint and changing administrator
claims, sign out and sign in again to obtain a new Firebase ID token.

The revised backend requires the protected Realtime Database `admin_user` UID
and a Firebase `admin: true` custom claim on that same user. Run
`python manage_admin.py grant <firebase-auth-uid>` with authorized application
default credentials only after verifying the configured UID; use `revoke` to
remove the claim. Claim changes revoke refresh tokens, so the affected user must
sign in again. A new administrator must not be granted while another account
has the claim. Realtime Database and Storage rules cannot check token
revocation: previously issued ID tokens can remain valid until they expire.
Before transferring ownership, revoke the old claim and wait for its issued
tokens to expire. Storage rules trust the claim because they cannot read the
Realtime Database owner setting.

The local candidate rules are in
`../Planning/firebase_database_rules.proposed.json` and
`../Planning/fb_storage_rules.proposed`. Earlier emulator checks and 41
isolated live Database/Storage checks verified public catalogue reads,
customer isolation, owner/backend access, immutable messages and profile-image
permissions at the time they were run. The original Storage snapshot in
`../Planning/fb_storage_rules.log` is historical. The owner-only feed write
rules and backend-only profile Storage rules are published and were verified
with live public reads and a disposable authenticated profile upload/download.
The database deletion guards are also published; they have no effect until
a server-only deletion marker is written. Verify each Firebase console
ruleset before a further rollout.

The protected `backend_user` value must match the dedicated Firebase Auth UID
used by the backend and website. The backend caches `admin_user` at startup and
must be restarted after an owner change. Neither setting is client-writable.
Preserve private rollback snapshots and repeat emulator and isolated live
checks when updating these rules; do not restore the permissive original rules
as a routine troubleshooting workaround.

## Profile images

The deployed `/accounts/profile-images/<uid>` endpoint serves authenticated
profile images and accepts image uploads only for the verified requester. It
uses the service account to access Storage without generating Firebase download
tokens. It accepts PNG, JPEG, GIF, WebP and HEIC images below 10 MiB. The nginx
upload limit is raised only for this endpoint. Responses are private and
non-cacheable.

Previously, Firebase metadata reads could generate a download token even for
an object uploaded without one. The published rules and local candidates
`../Planning/fb_storage_rules.proposed` and
`../Planning/fb_storage_rules.private_profiles` deny direct profile access
while keeping catalogue and logo access unchanged. The app and website use
the authenticated backend endpoint for profile images. Legacy profile-photo
tokens were removed from production after testing authenticated reads and
revocation on a disposable photo. The cleanup targeted only
`users/<uid>/pfp.png`, used generation and metageneration preconditions, and
verified that old links were denied without changing image bytes or unrelated
metadata. Storage rules alone do not invalidate an existing token URL.
Never revoke catalogue or logo tokens as part of profile cleanup.

Run candidate emulator checks from `../Planning/` with
`firebase emulators:exec --project demo-hair-security --config firebase-emulator.json --only database,storage "$(command -v node) test_firebase_rules.mjs"`.

## Calendar closures

Authenticated customers can read upcoming London-date closures with
`GET /appointments/closures`. The verified owner can block a whole day or edit
its customer-visible reason via `POST /appointments/closures` with
`{"date":"YYYY-MM-DD","reason":"..."}`; a JSON `null` reason reopens the date.
A single Firebase transaction updates the existing `BlackListedDates` list
and its companion reasons. Existing appointments are not changed or cancelled.
This route does not enable checkout or change payment or refund execution.

`POST /appointments/retract_refund_request/<appointment_id>` lets the
authenticated appointment customer withdraw a pending request. Ownership and
removal are checked in one Firebase transaction. Repeated withdrawals do not
change other requests, cancel the appointment, or contact Stripe.

## Account deletion

The app uses `GET` and `POST /accounts/deletion` for eligibility and confirmed
deletion. Both routes are off by default (`ACCOUNT_DELETION_ENABLED=0`);
Apple-linked accounts have a separate verification gate
(`ACCOUNT_DELETION_APPLE_VERIFIED=0`). The app does not call the legacy routes.
Before enabling deletion, verify the database anti-recreation rules and test
a disposable account through the deployed backend. Verify device topic
cleanup and interrupted deletions, and confirm that no legacy booking writer
can create data after the eligibility check. The Realtime Database rules
reject legacy appointment, receipt, and payment-intent writes for customers
with a deletion marker. Privileged Admin SDK writers bypass these rules; any
future production checkout must check the marker in its booking transaction.
The database transaction removes
app records and stores a server-only marker; external cleanup is retried from
the same account without repeating Apple revocation once the marker exists.
The AWS service account needs `cloudmessaging.topicSubscriptions.delete` for
the current FCM API. Sending permission alone is not sufficient. Verify
unsubscription with a disposable device before opening deletion to customers.
If the current FCM API rejects an individual removal with `PERMISSION_DENIED`,
the backend tries the legacy Firebase Admin SDK method when available and
requires explicit success before removing the registration or Auth account.
Remove a completed marker only after confirming Firebase Auth deletion and
allowing at least one hour for previously issued Firebase ID tokens to expire.
Never remove a marker while cleanup is incomplete.

With both public switches off, set `ACCOUNT_DELETION_TEST_UID` to the exact
Firebase UID of one disposable production account and set
`ACCOUNT_DELETION_TEST_KIND` to `apple` (the default), `google`, `email`, or
`guest`. The account must have only the matching sign-in provider and cannot
be an admin. Guest and email sign-ins both use the password provider, but
guests must use the app's generated guest address. Restart the service, test
through Settings, then remove both settings and restart. Verify that the
deletion endpoint is closed again. Never enroll an existing customer or owner.

After guest signup or sign-in, the app proves ownership of both accounts to
`POST /accounts/guest-transfer`. The backend combines the guest's and the
destination customer's threads without touching other customers, then retires the guest profile,
notifications, and Auth login. Notification cleanup leaves shared device/topic
subscriptions in place for the destination account. If cleanup fails after transfer, the signed-in
account can retry using the transfer marker. Older orphaned guests are not
automatically swept.

For an already-split disposable customer, first verify the updated client and
publish the matching `chat_redirects` rules. With authorized application
default credentials, run `python manage_chat_merge.py <uid> --expect-chats 3`
to preview the merge. Add `--apply` only after verifying the exact test UID
and expected count. The command checks the count again inside the transaction
and rejects protected accounts. It prints counts, not chat contents.

Run the deletion and rules checks from `../Planning/Firebase stuff/` with
`firebase emulators:exec --project demo-hair-security --config firebase-emulator.json --only auth,database,storage "\"$(command -v node)\" test_firebase_rules.mjs && cd ../../HairAppChatStream && STORAGE_EMULATOR_HOST=http://127.0.0.1:29199 ACCOUNT_DELETION_EMULATOR_TESTS=1 .venv/bin/python -m unittest discover -s tests -p test_account_deletion.py"`.

### Isolated iPhone Apple revocation test

Register `com.hamheadon.hairapp.deletionsandbox` as a **separate primary**
Apple App ID with Sign in with Apple; do not group it with the live app.
Use a development profile for that App ID and the test iPhone. Configure
the Apple provider's Services ID and OAuth code flow in a non-production
Firebase project with Realtime Database. Associate its Apple
Services ID with the sandbox primary App ID and register
`https://<project>.firebaseapp.com/__/auth/handler` as the return URL.
Register the native sandbox bundle ID as an iOS app in that Firebase project.
The sandbox revocation request identifies that native bundle, matching the
Firebase iOS SDK; the Services ID stays configured separately for web sign-in.

Set `DELETION_SANDBOX_*` on AWS using a credential from that project and a
random access code; leave the live deletion flags at `0`. Do not share or
commit the Apple private key or Firebase service-account file. Build Debug
iOS with `-p:DeletionSandbox=true` and the sandbox provisioning profile.
The build shows only the test page and uses the gated `/accounts/deletion-sandbox`
route; it never launches the usual app Shell. The server enrolls only a
newly created Apple-only Firebase account, one per code, and confines the
database transaction to that code's `deletion_iphone_tests` fixture subtree.
The test never accesses booking data, Storage, or notification registrations.
Check the Apple settings entry (the App ID's display name, which can differ
from the installed app's name) before and after deletion without revoking it
manually. If Apple revocation fails, report the displayed HTTP status and
reason, not the access code. Verify the old
Firebase test UID no longer exists, then remove the access code to close the
test endpoint. An Apple prompt or sign-out on its own is not proof of revocation.

The agreed deletion policy blocks self-service deletion while a booking or
refund is unresolved. Once resolved, remove the account's profile data,
retain only necessary de-identified business records in the app, and keep
financial records in Stripe rather than retaining customer links or receipt
URLs in the app. Delete chat bodies by default. If the salon confirms a
retention obligation, any retained chat data must be owner-only and expire
automatically after 90 days. Configure the Services ID and OAuth code flow in
Firebase's Apple provider. The live revocation request uses the production iOS
bundle ID (`com.hamheadon.hairapp`), not the sandbox bundle or the Services ID.
Verify revocation after a fresh production Apple sign-in
before enabling deletion for Apple-linked accounts. The legacy handler deletes
booking and payment data and must not be re-enabled as a substitute for
this flow.

The website's environment needs the values named in
`../HauseOfHWebsite/.env.example`; use rotated credentials and keep them and
the replacement service-account file out of source control. The website's
application-default credentials must be permitted to mint Firebase custom
tokens. Existing Firebase Storage download-token URLs can remain accessible
to anyone holding them even after rules are tightened; review and revoke
exposed download tokens as part of the rollout.

To run the isolated rule checks, from `../Planning/` run
`firebase emulators:exec --project demo-hair-security --config firebase-emulator.json --only database,storage "$(command -v node) test_firebase_rules.mjs"`.
This uses local demo emulators, not the live Firebase project.

## Stripe onboarding

Set `STRIPE_ONBOARDING_BASE_URL` to the public HTTPS origin of this backend.
The owner can create or resume a Stripe-hosted Standard account onboarding
session from the app. After returning, the owner must check its status in the
app; the new account is marked active only when Stripe reports that details
were submitted and charges are enabled. The return and refresh pages do not
activate an account or expose onboarding links.

When checkout is repaired and re-enabled, it will require the new account to
be active; it will not silently route payments to the legacy account.
Already-created checkout sessions remain associated with their original account.

Live checkout is disabled. To exercise the integrated path, use an isolated
Firebase project and Stripe test key. Set `BOOKING_SANDBOX_FIREBASE_PROJECT`,
`DATABASE_URL`, and `SANDBOX_SERVICE_ACCOUNT` (a server-local credential path),
and set `BOOKING_SANDBOX_STRIPE_ACCOUNT` to a charges-enabled connected test
account. Configure `STRIPE_WEBHOOK_SECRET` and `STRIPE_ONBOARDING_BASE_URL`,
then set `BOOKING_SANDBOX_CUSTOMER_UID` to the disposable sandbox customer's
Firebase UID and set `BOOKING_SANDBOX_ENABLED=1`. Other customer UIDs cannot
read sandbox availability or create checkout sessions. The sandbox project needs its own
`admin_user` UID and catalogue; owner actions also require `admin: true` on
that Firebase account. Initialize or migrate the booking subtree before
enabling checkout: stop old sandbox writers (including the webhook handler)
and run `python migrate_booking_sandbox.py --project <sandbox-project-id>`.
The script atomically moves the catalogue, blocked dates, ledger, appointments,
bookmarks and refund requests into `booking_sandbox`; it does not copy chat or
account data. Start the new release after the move. To roll back, stop the
new writers, run the same command with `--rollback`, then start the old release.
Keep the checkout gate off during the cutover; Stripe can retry failed deliveries.
Configure Stripe's **Connected accounts** webhook at
`/appointments/stripe_webhook` for `checkout.session.completed`,
`checkout.session.expired`, `checkout.session.async_payment_succeeded`,
`refund.created`, and `refund.updated`. Disabling new sandbox checkout does
not disable webhook reconciliation. Use `/booking-sandbox/appointments/`
with a sandbox Firebase ID token to create checkout; sandbox owner refund
and recovery routes use that same prefix. The regular app's `/appointments/`
route stays disabled and uses no sandbox data. No legacy checkout session is
migrated automatically.

For the iPhone test build, set `BookingSandboxFirebaseApiKey` to the sandbox
web app's public Firebase client API key and build from the MAUI project:

```sh
dotnet build -f net11.0-ios -c Debug -p:RuntimeIdentifier=ios-arm64 \
  -p:BookingSandbox=true \
  -p:OutputPath=bin/BookingSandbox/net11.0-ios/ios-arm64/ \
  -p:IntermediateOutputPath=obj/BookingSandbox/net11.0-ios/ios-arm64/
```

Use an Apple development profile that covers `com.hamheadon.hairapp.bookingsandbox`.
The sandbox build installs separately and does not initialize regular Firebase
or push notifications. Provision an email/password account matching
`BOOKING_SANDBOX_CUSTOMER_UID`, and add the `iphone-booking-sandbox` catalogue
item (30 minutes, `Price: 5`) under `booking_sandbox/HairDos`. On the phone, use a
Stripe test card, then return to the same form and tap **Open or check test
checkout**. Turn off `BOOKING_SANDBOX_ENABLED` in the effective service
environment after testing; signed webhooks can still reconcile existing sessions.

The server prices from the catalogue and checks blocked London dates and
overlaps in the same Firebase booking-subtree transaction as the hold, including existing
appointments. Booking, bookmark and refund state changes are committed
together. Chat and profile writes are outside the sandbox booking transaction.
Contention still grows with the volume of booking data and concurrent booking
writes; measure both before live activation. The sandbox subtree is for Firebase
Admin access only. The regular app's database layout and rules are unchanged.

Use the same client request ID after a timeout. The server persists the quote
before contacting Stripe and never expires a hold using only its local clock.
New Checkout sessions use Stripe's Endive API with a card-only allowlist.
An older hold without an attached session must be reconciled rather than
retrying its idempotency key with different Stripe parameters.
An owner can call `POST /booking-sandbox/appointments/reconcile/<booking_id>` on the isolated
deployment after missed events. It reads Stripe on the original connected
account; missing or ambiguous provider records require operator review.
Never delete a hold with uncertain payment state. Stripe refund retries are
bounded by the provider's idempotency window and preserve the payment record.
To test transaction contention against the local demo database, run from
`../Planning/`:
`firebase emulators:exec --project demo-hair-security --config firebase-emulator.json --only database 'cd ../HairAppChatStream && BOOKING_EMULATOR_TESTS=1 python -m unittest discover -s tests -p test_booking_emulator.py'`.

The AWS sandbox accepted real signed Stripe events for a GBP 5 payment, its
full refund, and an unpaid expiry. Replaying the original paid and refunded
events did not recreate the appointment. Authenticated checkout and refund
routes were also exercised in an isolated AWS process while public creation
remained gated. Before live activation, rehearse recovery of a missed event,
validate root transaction load, and verify the full flow from an installed
client. Direct customer refund execution is disabled; customers can still
submit refund requests.
The `/new_appointment` callback accepts
only the authenticated Firebase backend account and checks the persisted
appointment before notifying its customer. Any separate webhook sender must use
the same Firebase backend identity over a trusted HTTPS endpoint. The old
backend's unauthenticated sender is not compatible with this callback.
