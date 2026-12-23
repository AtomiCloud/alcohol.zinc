# LazyTax email templates

Templates retain the existing LazyTax design in `App/Templates/Email/emails/lib`:
white cards on a slate background, navy serif headings, gradient actions and
two-column receipt details. The Friendly (B) restyle is deferred. Pixel-based
styling, larger readable text, wrapping fixes and accurate billing copy remain.
Only welcome includes the decorative panda; the small brand logo appears everywhere.

## Build and delivery

Run `task email:build` before building .NET. React Email inlines the Tailwind
styles and exports to `App/Templates/Email/templates/` (ignored build output).
The .NET build embeds that HTML. Production subjects live in
`App/Modules/Notification/EmailTemplates.cs`, not the TSX `subject` prop.

Use `task email:dev` for browser previews. The admin-only email test endpoint is
`POST /api/v1/Email/{template}/{recipient}`. It sends real email; use only with
approval and a nominated test inbox. It supports the eight Zinc notification
templates, not the auth connector described below.

## Logto sign-in emails

Logto sends its own one-time-code emails (sign-in, sign-up and the rest). Zinc
does not send them. The approved templates (look B) live in
`App/Templates/Logto/`:

- `<UsageType>.html`, one per Logto usage type: `SignIn`, `Register`,
  `ForgotPassword`, `OrganizationInvitation`, `Generic`,
  `UserPermissionValidation`, `BindNewIdentifier`, `MfaVerification` and
  `BindMfa`. Each file is the whole email. It has 2 placeholders:
  `{{code}}`, which Logto fills in, and `{{assetBase}}`, which the install
  script fills in per landscape.
- `subjects.json`: the subject for each usage type (plus the copy used in the
  mockups).

The emails load `wisp-nap.png` and `gaegu-lazytax.woff2` from that
landscape's argon (`public/images/email/`), so the argon version that has them
must be deployed there first:

| Landscape | `{{assetBase}}`                                                   |
| --------- | ----------------------------------------------------------------- |
| pichu     | `https://argon-alcohol-pichu.kirinnee.workers.dev/images/email`   |
| pikachu   | `https://argon-alcohol-pikachu.kirinnee.workers.dev/images/email` |
| raichu    | `https://lazytax.club/images/email`                               |

Without the picture or the font the email still reads well. The font needs
`Access-Control-Allow-Origin: *` (argon's `public/_headers`).

These files are **not installed by a Zinc deployment**. They are the source of
truth; Logto keeps its own copy in the connector's configuration.

### The connector

Each landscape's Logto (`AtomiCloud/aldehyde.logto`) sends email through the
`aws-ses-mail` connector. On pichu its ID is `kiugkn7j7xor`. The connector
config holds the SES keys, `region`, `emailAddress` (the From address),
`configurationSetName` and `templates`. Each template is
`{ usageType, subject, content }`. The connector always sends `content` as HTML
and has no `contentType` field. The From address is used as is, so a sender
name needs the `Name <address>` form. Pichu uses
`LazyTax <noreply@auth.lazytax.club>`.

Logto's own email templates (`/api/email-templates`) win over the connector's.
Keep that list empty, or update it too.

### Reinstalling

Do one landscape at a time, with approval. Back up the current templates first.

1. Get a Management API token. The client is `Auth.Management.Id` in that
   landscape's `App/Config/settings.<landscape>.yaml`; its secret is
   `ATOMI_AUTH__MANAGEMENT__SECRET` in the `zinc` secret of the `alcohol`
   namespace.

   ```bash
   L=https://api.lithium.alcohol.pichu.cluster.atomi.cloud
   SECRET=$(kubectl get secret zinc -n alcohol \
     -o jsonpath='{.data.ATOMI_AUTH__MANAGEMENT__SECRET}' | base64 -d)
   TOKEN=$(curl -s -u "q821ucbj78gyppgqsx179:$SECRET" \
     -d grant_type=client_credentials -d scope=all \
     -d resource=https://default.logto.app/api "$L/oidc/token" | jq -r .access_token)
   ```

2. Read the connector and back up its templates:

   ```bash
   curl -s -H "Authorization: Bearer $TOKEN" "$L/api/connectors/kiugkn7j7xor" > connector.json
   jq .config.templates connector.json > templates-backup.json
   ```

3. Replace only `config.templates`, keeping every other config field, then
   read the connector again and compare. The script fills in `{{assetBase}}`
   for the landscape and stops if any placeholder other than `{{code}}` is
   left:

   ```bash
   scripts/logto/email-templates.sh pichu connector.json > patch.json
   curl -s -X PATCH -H "Authorization: Bearer $TOKEN" \
     -H 'Content-Type: application/json' --data @patch.json \
     "$L/api/connectors/kiugkn7j7xor" > /dev/null
   rm patch.json connector.json # they hold the SES keys
   ```

4. Send 1 real sign-in code to a test inbox. Check that it arrives as HTML,
   the picture loads and the sender is right.

To undo, PATCH the backup the same way, with this body:

```bash
jq --slurpfile t templates-backup.json '{config: (.config | .templates = $t[0])}' \
  connector.json > patch.json
```

## Compatibility checks

- Keep layout and detail rows table-based; use inline styles from the exporter.
  Core layout must work without media queries, web fonts, JavaScript or images.
- Keep codes and all financial details as text, with meaningful image alt text.
- Test 320px and wider layouts with long names and values, blocked images, and
  removed head styles, as well as desktop rendering.
- Buttons have no fixed minimum width and stay within their container. The
  gradient has a solid orange fallback for clients without gradient support;
  rounded corners may degrade to square corners.
- The layout declares light mode. Gmail and other apps can still force color
  inversion; browser dark preference is not a substitute for real inbox tests.
- Before release, send approved samples to Apple Mail on iPhone, Gmail on
  Android and browser Gmail/Outlook. Confirm wrapping, tap targets, dark mode,
  image blocking, code selection and the actual link destinations. Browser
  previews and WebKit approximation alone do not certify those clients.
