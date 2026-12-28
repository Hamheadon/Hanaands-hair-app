# UX Gaps

Showing Loading Status

- [x] Showing loading status while logging out
- [x] Showing loading status while logging in
- [x] Showing loading status while deleting account
- [x] When creating/editing profile

Reducing loading speed
- [ ] Starting the app
- [ ] Logging in and out

Miscellaneous gaps

- [x] Navigating to chat from clicked notifications
- [x] Chats page for admin should show unread messages count for each chat. It should also separately indicate where the last messages for chats were yesterday, and indicate the date if older than yesterday.
- [x] Admin can only delete hairDo, but they should be able to edit them as well


# UI Gaps

- [x] Every page needs major UI revision except maybe the HairDos Page, chat page, chats page and feed page which just need minor shake ups.
- [x] More personalisation is needed specifically on the settings page. Show the user profile picture and a welcoming message like "Hey, [username]! How are you today?"


# Bugs
 - [x] I got an "Unable to refresh conversations. Please try again" error after logging out
 - [x] Chats Page for the admin doesn't automatically load the chats on first navigation
 - [x] Clicking the 'Category' filter on the HairDos page quite simply crashes the app


## Verification notes

- Use white, black, and the app's green and gold palette. Reserve red for errors, not ordinary surfaces or outlines.

- Account-action progress and the Settings greeting/photo are implemented. Guest Settings rendered on iPhone; signed-in profile/photo and action-progress behavior still need device checks.
- Guest chat transfer was previously verified on a production iPhone: the transferred chat appeared and the old guest account was retired. After a later Google sign-in failure while queuing a transfer, the queue was updated to preserve multiple guest sessions per destination. Queue regression tests passed and Google sign-in succeeded on the affected iPhone after redeployment. Two sequential transfers to the same existing account were verified on iPhone: the original chat and both guest chats appeared. The interrupted-transfer retry passed in the Firebase emulator (the second transfer succeeded while the first was blocked, and the first succeeded on retry) but was not exercised on-device.
- The iPhone launch crash recurred in CoreCLR before app code ran: `MvidMismatchFatalError` while loading base system assemblies. The crash binary UUID matched the shared Debug bundle. Building with both a fresh `IntermediateOutputPath` and a fresh `OutputPath`, then installing the new signed bundle over the existing app without clearing data, restored two cold launches on the iPhone. The exact mismatched artifact is still unknown. Use both fresh paths for recovery; isolating intermediates alone still writes to the shared app bundle.
- Verified on iPhone: an account with an existing chat and a transferred guest chat lists both conversations, newest first, and tapping each row opens its own messages. The selected conversation is passed directly to the page so Shell query callbacks cannot replace it with the default. Accounts with zero or one conversation still open directly.
- The chat redirect rules are live. A targeted production merge combined the approved test account's three conversations into one; database readback verified all 11 messages and both redirects, and the merged conversation was confirmed in the app. Tapping an old notification for a retired chat ID has not been confirmed. Automatic merging on future guest transfers has not been deployed, and no other account was migrated.
- Chat notification taps wait for startup navigation and use the supplied conversation ID. New pushes carry only the ID in the navigation payload; taps also accept older pushes with a nested message. Live push delivery and tap-to-chat navigation were confirmed on iPhone in both directions. A native notification tap after the iPhone app was force-quit launched it directly into the correct chat. Android still needs device verification.
- The live notification publisher sends direct chat alerts without suppressing an entire account based on socket presence. A failed Firebase send to one device no longer prevents trying the others. The iOS delegate forwards remote responses and foreground presentation to Firebase, while local reminders keep their existing handler.
- Foreground notification checks are reopened. The app uses the existing per-connection socket delivery for chat updates. An incoming foreground push also reloads the authorized conversation (following chat redirects) and reconciles messages by ID, so socket and push do not duplicate rows or messages. The active app uses a themed banner for remote notifications and local reminders, except when that exact chat is visible with no modal covering it. Background and locked devices still receive native alerts; there is no account-wide push suppression.
- Foreground verification: iOS and Android builds, chat payload and appointment-clock harnesses, and the socket/notification backend tests passed. On iPhone, the owner Chats list updated its preview and unread count without a pull-to-refresh and showed one themed banner. With the matching chat visible, the message appeared once without a banner. On an unrelated page, one themed banner appeared without changing pages, and tapping Open navigated to the correct conversation. Two-device recipient checks passed: native alert on the backgrounded device plus banner on the foreground device; silent update in chat plus banner on the other device's Chats list; two banners on Feed; and two silent updates with both chats in focus. These checks do not distinguish socket delivery from push fallback. Still verify delivery with the socket disconnected, local reminder presentation, Android delivery and retired-ID taps.
- The live socket service relays saved messages silently to the sender's other authenticated connections, excluding the originating socket. Recipient push delivery is unchanged. The 10-test socket suite verified both sender roles, path-reset-safe database reads and an offline recipient. Live diagnostics exposed that Pyrebase resets its database path after the first read, causing the server to query `/messages/<id>` instead of `/chats/<chat>/messages/<id>`; the live server now reconstructs that path for each read and restarted successfully. A two-device sender check passed after the fix.
- Public live account deletion is enabled. The live backend was updated with the tested deletion module and chat merge helper, then restarted with `ACCOUNT_DELETION_ENABLED=1` and `ACCOUNT_DELETION_APPLE_VERIFIED=1`. The 20-test deletion suite passed, the live source hashes matched the tested files, and an unauthenticated `/accounts/deletion` request returned 401 instead of the disabled 503. Apple-linked deletion uses the live bundle identifier and authorization-code revocation. The app's deletion flow is already installed on the iPhone; verify a disposable account only if a test account is available.
- The Category filter now uses a native text prompt on the page that opened it. The catalogue harness exercises applying, clearing and cancelling the prompt with search and price filters active. The original crash was not reproduced on-device.
- Admin catalogue details now expose an Edit action. The edit form pre-fills existing fields, updates the same HairDo ID, uploads only a newly selected image, and avoids sending a “new hair-do” notification. The focused edit harness and iOS build passed; verify editing and image replacement on the iPhone.
- The owner chat list loads previews before fetching profile names and photos. Refresh results and alerts are scoped to the active owner session and page appearance. Rows show a badge for nonzero unread counts and use device-local day labels. The timestamp harness covers midnight across a year boundary; verify first entry, pull-to-refresh and sign-out during a load on-device.
- The startup modal now shows a spinner and phase-specific status. The lifecycle harness verifies session recovery, a single startup attempt and the final "Opening the app..." status.
- Sign-in and sign-out now run independent network/device tasks concurrently: guest transfer, notification registration and socket setup can overlap, and notification unregistration can overlap with socket disconnect. iPhone and Android builds plus the startup lifecycle harness passed. Device timing baselines are still needed before claiming a measured speed improvement.
- The iOS build compiled the palette-aligned changes for the sign-in, profile setup, Settings, HairDo editor/details, appointment form/details/time-slot/calendar, refund queue, customer list, Stripe onboarding, email verification and customer conversation list pages. These are visual changes; verify the final layout and control behavior on-device.
- The sign-in page now uses the official Apple Sign in with Apple artwork and Google-approved Continue with Google textures. The Google variants use the official transparent G icon, Google Sans Medium, and approved light/dark colors. iPhone and Android builds passed. The iPhone light-mode black square/extra dot issue was reproduced in the older bundle and fixed by replacing the G icon with Google’s official transparent asset; the corrected bundle was installed and confirmed on-device.
- Owner Settings now exposes a date-range CSV transaction export. The backend authorizes only the owner, validates dates and limits the range to 366 days, then returns Stripe balance transactions for the active connected account. Report and onboarding tests passed, both iPhone and Android builds passed, and the live backend restarted with the endpoint returning its expected unauthorized status without credentials.
- Debug session timing logs cover interactive sign-in, sign-out and guest setup, and startup session/navigation. Guest creation no longer waits an extra 1.5 seconds after Firebase confirms the profile write. Collect repeated device baselines before changing the order of startup work.
- Appointments now has Upcoming and Past filters, plus an owner-only Refunds filter that loads pending requests independently of the appointment date. Past appointments expose their existing receipts when available; this is not a complete transaction report.
- Empty appointment lists now show the tumbleweed animation and a username-personalized message for Upcoming, Past and owner Refunds. The iPhone build was installed and the no-upcoming state was confirmed with the username and animation visible.
- Signed-in owners and customers can explicitly add bookings to their device calendar from Upcoming. Pull-to-refresh reloads the list without opening a calendar permission prompt. The current import still uses a per-account cloud flag and does not remove exported events on cancellation; per-device imports, existing event migration and cancellation behavior need a separate design and device verification.
- On iOS and Android, loading Upcoming reconciles local reminders against saved appointments. It does not require a live booking socket event. Removed or changed bookings are reconciled at the next successful load; scheduling still requires notification permission. Verify native delivery and cancellation on a handset.
