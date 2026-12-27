---
extensions: .gd
words: game, games, pygame, pacman, pac-man, snake, tetris, pong, breakout, platformer, maze, sprite, spil
---
## Games
- Starting without an error says nothing. Test the play itself: a small script without a window creates the game, calls update() for a few hundred frames, and checks with assert that the player is still alive after the first seconds, that a key moves the player, that points and lives change as they should, that the next level comes, and that a restart begins with full lives. In pygame, set os.environ["SDL_VIDEODRIVER"] = "dummy" before the import.
- Speed is in units per second and not per frame. The loop runs 60 times a second, so something that moves on a grid needs a timer, such as one square every 0.2 seconds. Enemies are a little slower than the player.
- Enemies begin far from the player. After losing a life everybody goes back to the start, and the player cannot be hit for about two seconds. Otherwise one touch costs all lives at once.
- Never count characters of a map by hand. Write the rows roughly, and let the code make every row equally long when it loads them (ljust), with a closed wall around it. Or make the map with code.
- What has to be collected must be reachable: when a map is loaded, walk through it from the start (flood fill) and leave out what cannot be reached. Otherwise a level can never be won.
- Give walls and floor clearly different colours, and show score, lives and level from the values that really change.
- Go through every screen once: start, menu, play, pause, game over, next level, won. Every one needs a way in and a way out, and the menu shows which choice is selected.
