# Phone Access

See how your projects are doing, and start and stop the queue or a single project, from a phone, a tablet or another computer. Off by default.

## Connect for the First Time

1. Install [Tailscale](https://tailscale.com/download) on the PC and on the phone, and sign in to the same account. It joins your devices in a private network that also works away from home, and is free for personal use.
2. Turn on **Settings → Phone access** in OK-Manager. It shows an address and a pairing code.
3. Open that address in the browser of the phone and enter the code. Every browser needs it only once.

There is also an Android app, [OK-Mobile](https://github.com/HouV001/ok-mobile). It looks the same, and tells you when a run has ended even when it is closed. The page and the app both come from that project, which is maintained separately.

## What You Can Do

- **Run**: see progress, pictures and the log; start and stop the manual queue or a single project.
- **History**: results of the last 7 days, with reasons for failures and the last picture.

Which projects are in the queue, task plans and all other settings are changed on the PC.

## Security

- While it is off, it listens nowhere and keeps no logs or pictures for phones.
- While it is on, it only listens on the Tailscale address of this PC. It cannot be reached from the local network or the Internet, and no other server is involved.
- A pairing code is valid for 5 minutes, and for one use or five wrong tries. After that every request needs a key, of which the PC only keeps the SHA-256.
- Only requests from this very page are accepted, none from other websites.
- If you lose the phone, remove it under **Settings → Phone access**. It is cut off at once.

## Questions

- **It does not connect**: check that the PC is awake, that OK-Manager is running, and that Tailscale is connected on both sides with the same account.
- **The browser says "Not secure"**: it says so for every address that starts with http. Tailscale encrypts the traffic.
- **The PC is locked, or Remote Desktop was closed**: the phone can still connect, but projects on the main desktop may not be able to control their game.
- **It says that no password is saved for the child session**: connect once on the **Child Session** page of the PC and tick "Remember me".
