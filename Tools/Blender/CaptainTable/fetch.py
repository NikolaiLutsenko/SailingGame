"""
Downloads what table.py lays on the captain's table into <assets>: everything is CC0 (the list and the licences:
Assets/_Project/Art/CareerCabin/SOURCES.md).  python fetch.py <assets>
"""
import json, os, sys, urllib.parse, urllib.request

ROOT = sys.argv[1]
MODELS = ("seadogs_compass", "brass_candleholders", "vintage_pocket_watch")
PHOTOS = (("File:1796 Spanish Colonial 8 Reales (25575356177).jpg", "coins.jpg"),
          ("File:Octant, George Adams, London, c. 1760 - Museu da Ciência da Universidade de Coimbra - University of Coimbra - Coimbra, Portugal - DSC09126.jpg", "octant.jpg"))


def get(url):
    return urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "asset-browser/1.0"}), timeout=90).read()


def save(url, *path):
    p = os.path.join(ROOT, *path)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    with open(p, "wb") as f: f.write(get(url))
    print(p)


for name in MODELS:
    g = json.loads(get("https://api.polyhaven.com/files/" + name))["gltf"]["2k"]["gltf"]
    save(g["url"], name, name + ".gltf")
    for k, v in g["include"].items(): save(v["url"], name, *k.split("/"))
wood = json.loads(get("https://api.polyhaven.com/files/wood_table_worn"))
for k, size in (("Diffuse", "4k"), ("Rough", "2k"), ("nor_gl", "2k")): save(wood[k][size]["jpg"]["url"], "wood", k + ".jpg")
for title, name in PHOTOS:
    q = urllib.parse.urlencode(dict(action="query", format="json", prop="imageinfo", iiprop="url", iiurlwidth=1600, titles=title))
    page = next(iter(json.loads(get("https://commons.wikimedia.org/w/api.php?" + q))["query"]["pages"].values()))
    save(page["imageinfo"][0]["thumburl"], name)
save("https://openaccess-cdn.clevelandart.org/1916.50.1/1916.50.1_print.jpg", "pistol.jpg")
