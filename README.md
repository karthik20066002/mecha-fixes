# mecha fixes

fixes for mecha simultactics networking bugs

- breaker crash fix
- mismatched connections log spam
- no more kick after 10s mismatch, heals instead
- abandon witnesses also over lobby chat
- steps also over netcode, no more 1 msg/s queue
- connections deduped and staggered, big lobbies should actually start now

## install

bepinex, put the dll in `BepInEx/plugins`
melonloader, put the dll in `Mods` in the game root

see releases for downloads. everyone in the lobby needs the same version. bepinex and melonloader builds work together.

- karthik
