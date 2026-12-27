---
description: a complete game in a maze with pygame, such as Pac-Man: startup screen, menu, 5 levels, dots, power pellets, ghosts, lives, pause, and a test that plays it
words: pacman, pac-man, maze, labyrinth, labyrint
needs: python, pyton, pygame, py
---
This works and is tested. Keep how it is built, and change what the user asked for:
- LEVELS in game.py: names, number and speed of the ghosts, colours, how open the maze is. More levels are more lines.
- The title in draw() and in main(), the texts of the screens, and how the figures are drawn.
- New rules, such as fruit or a bonus, go into Game.update(), and get an assert in test_play.py.
- The mazes are made by make_maze(). Never write mazes by hand.
After every change run: python test_play.py. It plays every level without a window and must end with "All played".
