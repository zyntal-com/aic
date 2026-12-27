"""Plays the game without a window. Run: python test_play.py"""
import os

os.environ["SDL_VIDEODRIVER"] = "dummy"
import pygame
import game as g

FRAME = 1 / 60
pygame.init()
screen, font = pygame.display.set_mode((g.COLS * g.CELL, g.TOP + g.ROWS * g.CELL)), pygame.font.Font(None, 32)


def frames(game: g.Game, seconds: float) -> None:
    for _ in range(int(seconds / FRAME)):
        game.update(FRAME)


game = g.Game()
seen = set()
for key in (None, pygame.K_RETURN, pygame.K_DOWN, pygame.K_RETURN, pygame.K_1, pygame.K_p, pygame.K_p):
    if key:
        game.key(key)
    seen.add(game.state)
    g.draw(screen, game, font, font)
assert seen == {"splash", "menu", "levels", "playing", "paused"}, seen

for level in range(len(g.LEVELS)):
    game.start(level)
    assert set(game.distances(game.player_start)) == game.free, "not everything can be reached"
    frames(game, 1.5)
    assert game.lives == 3, "a life was lost right after the start"
    game.ghosts = []                                      # alone, the level must be winnable
    while game.state == "playing":
        way = game.distances(min(game.dots, key=game.distances(game.player).get))
        game.wanted = min(g.KEYS.values(), key=lambda d: way.get((game.player[0] + d[0], game.player[1] + d[1]), 999))
        frames(game, g.PLAYER_STEP + FRAME)
    assert game.state == ("cleared" if level + 1 < len(g.LEVELS) else "won"), game.state
    g.draw(screen, game, font, font)

game.start()                                              # with power, the player eats the ghost
game.safe, game.power, game.ghosts[0] = 0.0, 3.0, game.player
points = game.score
game.update(FRAME)
assert game.lives == 3 and game.score == points + 200 and game.ghosts[0] == game.homes[0], "a ghost cannot be eaten"
assert len(game.powers) == g.POWERS and game.powers <= game.dots, "the large dots are not there"

game.start()
frames(game, 300)                                         # standing still must end badly
assert game.state == "game over" and game.lives == 0, (game.state, game.lives)
game.key(pygame.K_RETURN), game.start()
assert game.lives == 3 and game.score == 0, "a new game does not begin fresh"
print("All played: every screen, every level can be won, and the ghosts are dangerous.")
