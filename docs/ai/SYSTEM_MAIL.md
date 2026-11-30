# System Mail

## Current Host State

On 2026-11-30 Postfix was installed on the server with the Gmail submission
relay `[smtp.gmail.com]:587`, authenticated SMTP enabled, and mandatory
certificate-verified TLS. The Gmail app password is configured in the
root-owned `/etc/postfix/sasl_passwd` and its Postfix hash database, both mode
`0600`. A sender canonical map rewrites submitted sender addresses to the
selected Gmail account. A separate alias map forwards local mail addressed to
`root` to the selected system recipient. Gmail accepted a test message sent
through the `root` alias; inbox receipt still requires recipient confirmation.

Postfix listens on loopback and on the gateway of the internal Docker network
`system-mail`, not the LAN interface. The network has a fixed bridge named
`br-system-mail` and a host UFW rule permits TCP 25 only from that network to
its gateway. Postfix trusts loopback and that network and rejects other SMTP
clients. A systemd drop-in orders Postfix after Docker. Keep the network and
its gateway stable: Postfix may fail to start if the configured address is
missing. Check current values without publishing the server's LAN address:

```sh
docker network inspect system-mail --format '{{(index .IPAM.Config 0).Gateway}} {{(index .IPAM.Config 0).Subnet}}'
sudo postconf -h inet_interfaces mynetworks defer_transports
sudo systemctl status postfix
```

SMTP on this private network is unauthenticated and unencrypted. Any container
attached to it can send mail to arbitrary recipients using the Gmail account
once delivery is enabled. Attach only trusted applications; do not connect
public proxies, untrusted containers, or entire existing networks. Docker
socket access itself is root-equivalent. Host processes can submit through
`127.0.0.1:25` or the local `sendmail` interface.

For a Compose application that already uses its default network, explicitly
attach the mail-sending service to both networks:

```yaml
services:
  app:
    networks:
      - default
      - system-mail

networks:
  system-mail:
    external: true
```

Set its SMTP host to the gateway returned by the inspect command above, port
`25`, with SMTP authentication and TLS disabled for this private hop. Use the
configured Gmail sender address and configure the intended recipient in the
application. Network attachment must be part of the application's persistent
Compose configuration; a manual `docker network connect` is lost when the
container is recreated. The MediaDock deploy notification script still requires its own TLS SMTP
URL and credential file, so it cannot use this plaintext local relay without a
separate implementation change.

## Favorite Movie Notifications

The API queues notifications when a new movie release is matched by IMDb ID to
an active user's favorite marked `ToDownload`. Each user's email address is
their account email. A message groups pending movies for one user and includes
only canonical title, year, and IMDb rating when available, never the torrent
URL. Existing releases are not backfilled. Disabling the marker or the user
before delivery discards their pending notifications. Series are excluded.

Delivery is disabled by default; newly discovered matches are still queued.
To enable it on the production host after the code and migration are deployed:

1. Verify the `system-mail` network, Postfix gateway, Gmail delivery, and the
  API container's eligibility to use this trusted network. Inspect the mail
  queue and confirm a test recipient has actually received mail.
2. Set `SYSTEM_MAIL_GATEWAY` to the inspected gateway and `SYSTEM_MAIL_FROM` to
  the configured Gmail sender in the host's protected MediaDock `.env`.
  Neither is the Gmail app password.
3. Set `SYSTEM_MAIL_ENABLED=true` in `/etc/default/mediadock-next-deploy`.
  The updated deploy script includes [the mail Compose override](../../compose.system-mail.yaml)
  on subsequent deployments. The previously installed deploy script does not
  include the override until it has been updated by a successful deployment.
4. Recreate the API using the approved deployment procedure with the current
  deployed image and both Compose files; preserve the Cloudflare network
  attachment and the existing API firewall and bind settings. A no-op deploy
  of the same commit does not recreate the container. Check the API is on
  `system-mail`, then verify mail receipt and the Postfix log and queue.

The API retries failed SMTP submissions on later worker cycles. Postfix's SMTP
acceptance is not proof of Gmail or inbox delivery; monitor the Postfix queue
and logs. If the API stops after Postfix accepts a message but before the
database commit, the message may be sent again. Pending and sent notification
records are removed if their associated release or user is deleted; rolling
back the notification migration drops all queued and sent records.

On 2026-11-30, the notification migration and API image `dbc7317` were verified
on the host. Delivery was enabled using the mail Compose override, and the API
was recreated with its existing image, bind, default network, and Cloudflare
network intact. A test message sent from the API container through Postfix was
accepted by Gmail; inbox receipt still requires recipient confirmation. The
deploy configuration includes the override for subsequent deployments.

## Gmail Credentials

Use a Gmail app password for an account with the required Google account
security settings. Never put the password in Git, chat, shell history, command
arguments, or logs. An administrator can enter it directly in an editor opened
with `sudoedit /etc/postfix/sasl_passwd`, using this format and removing the
spaces Google displays within the app password:

```text
[smtp.gmail.com]:587 sender@gmail.com:APP_PASSWORD
```

After saving, rebuild the root-only database with
`sudo postmap hash:/etc/postfix/sasl_passwd` and check that both source and
database remain `root:root` mode `0600`. The sender and local `root` recipient
are configured in `/etc/postfix/system-mail-sender` and
`/etc/postfix/system-mail-aliases`; rebuild the latter with `sudo postalias
hash:/etc/postfix/system-mail-aliases` after changes. The alias does not
override recipients explicitly supplied by applications.

Inspect the existing queue with `sudo postqueue -p` before changing delivery
settings. Test with an explicitly addressed message and verify receipt and the
mail log; a reachable SMTP port does not prove Gmail authentication or delivery.
Rebuild the hash database after changing credentials, then reload Postfix.

`/etc/sudoers.d/90-pwfeedback` enables visible asterisks for `sudo` password
prompts. It does not change SSH or other programs' password prompts, and it
reveals password length to anyone watching the terminal. Validate changes with
`sudo visudo -c`.