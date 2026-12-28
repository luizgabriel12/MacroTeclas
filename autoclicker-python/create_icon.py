"""Generate app icon for the auto-clicker."""
from PIL import Image, ImageDraw, ImageFont
import os

def create_icon():
    size = 256
    img = Image.new('RGBA', (size, size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)
    
    # Background circle with gradient effect
    for i in range(size // 2, 0, -1):
        ratio = i / (size // 2)
        r = int(100 + 80 * ratio)
        g = int(20 + 20 * ratio)
        b = int(200 + 55 * (1 - ratio))
        cx, cy = size // 2, size // 2
        draw.ellipse([cx - i, cy - i, cx + i, cy + i], fill=(r, g, b, 255))
    
    # Inner circle (cursor dot)
    inner_r = 40
    draw.ellipse(
        [cx - inner_r, cy - inner_r, cx + inner_r, cy + inner_r],
        fill=(255, 255, 255, 230)
    )
    
    # Click rings
    for ring_r in [70, 95]:
        draw.ellipse(
            [cx - ring_r, cy - ring_r, cx + ring_r, cy + ring_r],
            outline=(255, 255, 255, 150),
            width=3
        )
    
    # Small dots around (click particles)
    import math
    for angle_deg in range(0, 360, 45):
        angle = math.radians(angle_deg)
        dot_r = 8
        dist = 110
        dx = cx + int(dist * math.cos(angle))
        dy = cy + int(dist * math.sin(angle))
        draw.ellipse([dx - dot_r, dy - dot_r, dx + dot_r, dy + dot_r], fill=(255, 255, 255, 180))
    
    # Save as .ico
    icon_path = os.path.join(os.path.dirname(__file__), 'icon.ico')
    img.save(icon_path, format='ICO', sizes=[(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (16, 16)])
    print(f"Icon saved to {icon_path}")

if __name__ == '__main__':
    create_icon()
