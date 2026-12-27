# HauseOfH client

## Mac Catalyst sign-in

Session persistence uses MAUI SecureStorage and Apple Keychain. Install a
valid macOS development provisioning profile for the app's bundle identifier
and signing certificate before building Debug. The project automatically selects
a matching Apple Development identity and provisioning profile.

Both Mac entitlement files include the app-specific Keychain access group.
Do not disable signing or use an ad-hoc signature for sign-in testing:
successful Google OAuth does not guarantee Keychain access. A
`MissingEntitlement` error after the callback indicates a signing/Keychain
configuration problem, not an internet connectivity failure.

Build and restart the app after changing its signing settings. Hot Reload
cannot change the installed app's signature or entitlements.

## Saved-session recovery

iOS Keychain entries can survive uninstalling the app. A revoked or expired
saved session must return to sign-in without repeatedly reopening the startup
modal. Startup is attempted once per Shell instance, and feed-loading failures
are reported without escaping an asynchronous event handler. Connection
failures do not delete the saved session or temporary-chat history.

Run the focused checks with
`dotnet run --project tests/StartupLifecycle/StartupLifecycle.csproj` and
`dotnet run --project tests/AuthSession/AuthSession.csproj`.

The hairdo catalogue keeps existing items when a refresh fails, reports the
error, and permits retry. Run
`dotnet run --project tests/HairDosLoading/HairDosLoading.csproj` for the
initial-load, refresh-failure and recovery checks.
Run `dotnet run --project tests/HairDoImages/HairDoImages.csproj` for hairdo
photo selection, cancellation and cache-collision checks.
Run `dotnet run --project tests/CalendarSync/CalendarSync.csproj` for Apple
calendar instant conversion and multiple-bookmark synchronization checks.
Run `dotnet run --project tests/BookingCalendar/BookingCalendar.csproj` for
blocked-date and failed-date-load booking checks.

## Profile images

Profile images are downloaded and uploaded through the HTTPS backend using the
current Firebase ID token. The backend verifies the requester and only accepts
uploads for that requester. Catalogue and logo images remain public. Missing or
inaccessible profiles use the existing avatar fallback and log the failure
without logging credentials or private URLs.

Downloads replace cached images only after the whole response has been saved.
Failed refreshes preserve the existing cache, and incomplete temporary files are
removed. Older public profile-image token URLs still require separate Storage
metadata cleanup. Firebase metadata reads can create new download tokens while
the current Storage rules permit them. The stricter candidate rules are not live:
they must be deployed with compatible clients and the website before old tokens
are revoked.

Photo selection is independent of camera capture availability. Cancelling the
picker preserves a previously selected picture; copies use unique cache files
and failed copies are removed. A failed upload can be retried without the
already-created profile blocking its own username.

Run `dotnet run --project tests/ImageDownloads/ImageDownloads.csproj` for the
authenticated-request, failure, refresh and concurrent-download checks, and
`dotnet run --project tests/ProfileSetup/ProfileSetup.csproj` for setup retries
and username edits. Signed-in users can change their username and profile
picture under Account Settings → Edit profile. Email/password users can
request a password-change link there; Google and Apple passwords are managed
by their respective providers.

The Delete Account action checks eligibility with the backend before asking
for confirmation. On iPhone, Apple-linked accounts must confirm with Apple
again. Live self-service deletion remains disabled until the backend rollout
and provider checks are complete.

## Feed

The verified salon owner can edit the heading, add announcements, and tap an
existing item to edit, remove, or send it to subscribed customers. Saving a
feed item does not send a push notification automatically. The app keeps
using the public `feedHeading` and `policies` paths so existing customers can
read the updates.
Publish the tested candidate Realtime Database rules before using the editor
with the live database. The heading limit is 120 characters and each
announcement is limited to 1,000 characters.
The startup regression harness also checks owner-only add, edit, and removal:
`dotnet run --project tests/StartupLifecycle/StartupLifecycle.csproj`.

## Appointment times

Appointment dates and times are London wall time, independent of the device
time zone. Availability uses the corresponding London day, including 23- and
25-hour daylight-saving days. Times skipped or repeated during a clock change
must be reselected rather than silently interpreted.
Reminders are scheduled in the device time zone, 48 hours before the
appointment instant.

Run `dotnet run --project tests/BusinessTime/BusinessTime.csproj` for seasonal,
clock-change and device-time-zone regression checks, and
`dotnet run --project tests/AppointmentTime/AppointmentTime.csproj` for
availability and time-selection checks.
