"""Test GetAsyncKeyState - counts clicks by polling hardware state."""
import ctypes
import time

VK_LBUTTON = 0x01
VK_RBUTTON = 0x02
VK_MBUTTON = 0x04

user32 = ctypes.windll.user32
count = 0
was_pressed = False

print("=== GetAsyncKeyState Click Counter Test ===")
print("Click anywhere (even in a game). Press Ctrl+C to stop.")
print()

try:
    while True:
        state = user32.GetAsyncKeyState(VK_LBUTTON)
        is_pressed = bool(state & 0x8000)  # High bit = currently pressed
        
        if is_pressed and not was_pressed:
            count += 1
            print(f"Click #{count} detected!", flush=True)
        
        was_pressed = is_pressed
        time.sleep(0.001)  # 1ms poll
except KeyboardInterrupt:
    print(f"\nTotal clicks: {count}")
