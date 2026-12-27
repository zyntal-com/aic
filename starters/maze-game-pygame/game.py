"""A maze game: startup screen, menu, levels, lives. Run: python game.py"""
import random
from collections import deque

import pygame

CELL, COLS, ROWS, TOP = 32, 21, 21, 48          # squares; COLS and ROWS are odd, as the maze needs that
PLAYER_STEP, SAFE_TIME = 0.14, 2.0              # seconds per square; seconds without danger after a start
POWER_TIME, POWERS = 6.0, 4                     # seconds that the ghosts can be eaten; how many large dots there are
KEYS = {pygame.K_LEFT: (-1, 0), pygame.K_RIGHT: (1, 0), pygame.K_UP: (0, -1), pygame.K_DOWN: (0, 1)}
MENU = ["Start", "Choose level", "Quit"]
LEVELS = [                                       # everything that makes a level different
    {"name": "Garden", "ghosts": 1, "ghost_step": 0.34, "open": 60, "wall": (40, 110, 70)},
    {"name": "Harbour", "ghosts": 2, "ghost_step": 0.30, "open": 50, "wall": (40, 80, 160)},
    {"name": "Desert", "ghosts": 3, "ghost_step": 0.27, "open": 40, "wall": (170, 110, 40)},
    {"name": "Castle", "ghosts": 3, "ghost_step": 0.24, "open": 30, "wall": (110, 110, 130)},
    {"name": "Volcano", "ghosts": 4, "ghost_step": 0.21, "open": 24, "wall": (170, 50, 40)},
]
GHOST_COLORS = [(255, 70, 70), (255, 150, 220), (90, 220, 255), (255, 170, 60)]


def make_maze(seed: int, openings: int) -> set[tuple[int, int]]:
    """Returns the free squares. Everything can be reached, because the maze is dug out from the start."""
    rng, free, todo = random.Random(seed), {(1, 1)}, [(1, 1)]
    while todo:
        x, y = todo[-1]
        ways = [(dx, dy) for dx, dy in KEYS.values()
                if 0 < x + 2 * dx < COLS and 0 < y + 2 * dy < ROWS and (x + 2 * dx, y + 2 * dy) not in free]
        if not ways:
            todo.pop()
            continue
        dx, dy = rng.choice(ways)
        free |= {(x + dx, y + dy), (x + 2 * dx, y + 2 * dy)}
        todo.append((x + 2 * dx, y + 2 * dy))
    walls = [(x, y) for x in range(1, COLS - 1) for y in range(1, ROWS - 1) if (x, y) not in free and (x + y) % 2]
    return free | set(rng.sample(walls, openings))   # extra openings, so that there are ways to escape


class Game:
    """The rules. Knows nothing of the window, so a test can play it."""

    def __init__(self) -> None:
        self.state, self.choice, self.level, self.score, self.lives = "splash", 0, 0, 0, 3

    def start(self, level: int = 0) -> None:
        self.score, self.lives = 0, 3
        self.load(level)

    def load(self, level: int) -> None:
        self.level, self.info = level, LEVELS[level]
        self.free = make_maze(level + 1, self.info["open"])
        self.player_start = (1, 1)
        self.dots = self.free - {self.player_start}
        # The large dots: in the corners, as far as those are free.
        corners = [(1, 1), (COLS - 2, 1), (1, ROWS - 2), (COLS - 2, ROWS - 2)][:POWERS]
        self.powers = {min(self.dots, key=lambda s: abs(s[0] - x) + abs(s[1] - y)) for x, y in corners}
        self.place()
        self.state = "playing"

    def place(self) -> None:
        """Everybody at the start: the ghosts as far from the player as possible."""
        self.player, self.direction, self.wanted = self.player_start, (0, 0), (0, 0)
        far = self.distances(self.player_start)
        self.ghosts = sorted(self.free, key=lambda s: -far[s])[: self.info["ghosts"]]
        self.homes = list(self.ghosts)
        self.player_wait, self.ghost_wait, self.safe, self.power = 0.0, 0.0, SAFE_TIME, 0.0

    def distances(self, start: tuple[int, int]) -> dict[tuple[int, int], int]:
        found, todo = {start: 0}, deque([start])
        while todo:
            x, y = todo.popleft()
            for dx, dy in KEYS.values():
                if (x + dx, y + dy) in self.free and (x + dx, y + dy) not in found:
                    found[(x + dx, y + dy)] = found[(x, y)] + 1
                    todo.append((x + dx, y + dy))
        return found

    def key(self, key: int) -> bool:
        """Handles a key. Returns False to leave the game."""
        confirm = key in (pygame.K_RETURN, pygame.K_SPACE)
        if self.state == "playing":
            if key in KEYS:
                self.wanted = KEYS[key]
            elif key in (pygame.K_ESCAPE, pygame.K_p):
                self.state = "paused"
        elif self.state == "paused":
            self.state = "menu" if key == pygame.K_ESCAPE else "playing"
        elif self.state == "menu":
            if key in (pygame.K_UP, pygame.K_DOWN):
                self.choice = (self.choice + (1 if key == pygame.K_DOWN else -1)) % len(MENU)
            elif confirm and MENU[self.choice] == "Quit" or key == pygame.K_ESCAPE:
                return False
            elif confirm and MENU[self.choice] == "Start":
                self.start()
            elif confirm:
                self.state = "levels"
        elif self.state == "levels":
            if pygame.K_1 <= key < pygame.K_1 + len(LEVELS):
                self.start(key - pygame.K_1)
            elif key == pygame.K_ESCAPE:
                self.state = "menu"
        elif confirm:                                      # splash, cleared, game over, won
            if self.state == "cleared":
                self.load(self.level + 1)
            else:
                self.state = "menu"
        return True

    def update(self, dt: float) -> None:
        """Moves everything by the time that passed, so the speed is the same on every computer."""
        if self.state != "playing":
            return
        self.safe, self.power = max(0.0, self.safe - dt), max(0.0, self.power - dt)
        before = self.player
        self.player_wait += dt
        if self.player_wait >= PLAYER_STEP:
            self.player_wait = 0.0
            for way in (self.wanted, self.direction):      # turns as soon as that is possible
                square = (self.player[0] + way[0], self.player[1] + way[1])
                if way != (0, 0) and square in self.free:
                    self.player, self.direction = square, way
                    break
            if self.player in self.dots:
                self.dots.remove(self.player)
                self.score += 10
            if self.player in self.powers:
                self.powers.remove(self.player)
                self.power = POWER_TIME
        old = list(self.ghosts)
        self.ghost_wait += dt
        if self.ghost_wait >= self.info["ghost_step"]:
            self.ghost_wait = 0.0
            far = self.distances(self.player)
            self.ghosts = [self.step(g, far) for g in self.ghosts]
        # Also when they changed places, and so passed through each other.
        touched = [i for i, (g, o) in enumerate(zip(self.ghosts, old)) if g == self.player or (g == before and o == self.player)]
        if touched and self.power > 0:
            for i in touched:                              # eaten: it begins again at its own place
                self.ghosts[i] = self.homes[i]
                self.score += 200
        elif touched and self.safe == 0:
            self.lives -= 1
            if self.lives == 0:
                self.state = "game over"
            else:
                self.place()
        if self.state == "playing" and not self.dots:
            self.state = "cleared" if self.level + 1 < len(LEVELS) else "won"

    def step(self, ghost: tuple[int, int], far: dict[tuple[int, int], int]) -> tuple[int, int]:
        ways = [(ghost[0] + dx, ghost[1] + dy) for dx, dy in KEYS.values() if (ghost[0] + dx, ghost[1] + dy) in self.free]
        if random.random() > 0.7:
            return random.choice(ways)
        return max(ways, key=far.get) if self.power > 0 else min(ways, key=far.get)      # runs away, or comes closer


def draw(screen: pygame.Surface, game: Game, big: pygame.font.Font, small: pygame.font.Font) -> None:
    screen.fill((12, 12, 20))
    middle = screen.get_width() // 2

    def text(words: str, y: int, font: pygame.font.Font = small, color: tuple[int, int, int] = (235, 235, 235)) -> None:
        picture = font.render(words, True, color)
        screen.blit(picture, (middle - picture.get_width() // 2, y))

    if game.state in ("playing", "paused"):
        for x in range(COLS):
            for y in range(ROWS):
                if (x, y) not in game.free:
                    pygame.draw.rect(screen, game.info["wall"], (x * CELL, TOP + y * CELL, CELL, CELL), border_radius=6)
        place = lambda s: (s[0] * CELL + CELL // 2, TOP + s[1] * CELL + CELL // 2)
        for dot in game.dots:
            pygame.draw.circle(screen, (255, 230, 170), place(dot), 8 if dot in game.powers else 3)
        if game.safe == 0 or int(game.safe * 8) % 2:       # blinks while nothing can happen
            (x, y), size = place(game.player), CELL // 2 - 3
            pygame.draw.circle(screen, (255, 220, 40), (x, y), size)
            (dx, dy), wide = game.direction, size * (0.7 if pygame.time.get_ticks() // 120 % 2 else 0.25)
            if (dx, dy) != (0, 0):                         # the mouth, open in the direction it goes
                edge = (x + dx * (size + 2), y + dy * (size + 2))
                pygame.draw.polygon(screen, (12, 12, 20), [(x, y), (edge[0] + dy * wide, edge[1] + dx * wide), (edge[0] - dy * wide, edge[1] - dx * wide)])
        for ghost, color in zip(game.ghosts, GHOST_COLORS):
            weak = game.power > 2 or game.power > 0 and int(game.power * 6) % 2       # blinks when it is nearly over
            pygame.draw.circle(screen, (70, 90, 255) if weak else color, place(ghost), CELL // 2 - 4)
        text(f"Score {game.score}     Lives {game.lives}     Level {game.level + 1}: {game.info['name']}", 14)
        if game.state == "paused":
            text("PAUSED", 300, big)
        return
    text("MAZE GAME", 140, big, (255, 220, 40))
    if game.state == "splash":
        text("Press Enter", 320)
    elif game.state == "menu":
        for i, item in enumerate(MENU):
            text(f"> {item} <" if i == game.choice else item, 300 + i * 44, small, (255, 220, 40) if i == game.choice else (170, 170, 180))
    elif game.state == "levels":
        for i, info in enumerate(LEVELS):
            text(f"{i + 1}   {info['name']}", 280 + i * 40)
    else:
        text({"cleared": "Level cleared!", "game over": "Game over", "won": "You won all levels!"}[game.state], 290)
        text(f"Score {game.score}     Enter goes on", 340)


def main() -> None:
    pygame.init()
    screen = pygame.display.set_mode((COLS * CELL, TOP + ROWS * CELL))
    pygame.display.set_caption("Maze game")
    big, small, clock, game = pygame.font.Font(None, 84), pygame.font.Font(None, 32), pygame.time.Clock(), Game()
    running = True
    while running:
        dt = min(clock.tick(60) / 1000, 0.1)
        for event in pygame.event.get():
            if event.type == pygame.QUIT or event.type == pygame.KEYDOWN and not game.key(event.key):
                running = False
        game.update(dt)
        draw(screen, game, big, small)
        pygame.display.flip()
    pygame.quit()


if __name__ == "__main__":
    main()
