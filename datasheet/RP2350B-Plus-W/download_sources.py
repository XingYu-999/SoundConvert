import urllib.request, pathlib, concurrent.futures, hashlib, json, datetime, zipfile
root=pathlib.Path(r'D:\Github\SoundConvert\datasheet\RP2350B-Plus-W')
items=[('waveshare-wiki.html','https://www.waveshare.net/wiki/RP2350B-Plus-W'),('RP2350B-Plus-W.pdf','https://www.waveshare.net/w/upload/c/cd/RP2350B-Plus-W.pdf'),('RP2350B-Plus-W.zip','https://www.waveshare.net/w/upload/3/3e/RP2350B-Plus-W.zip'),('rp2350-datasheet.pdf','https://datasheets.raspberrypi.com/rp2350/rp2350-datasheet.pdf'),('hardware-design-with-rp2350.pdf','https://datasheets.raspberrypi.com/rp2350/hardware-design-with-rp2350.pdf'),('pico-c-sdk.pdf','https://datasheets.raspberrypi.com/pico/raspberry-pi-pico-c-sdk.pdf'),('radio-module-2-datasheet.pdf','https://pip-assets.raspberrypi.com/categories/1216-raspberry-pi-radio-module-2/documents/RP-008943-DS-6-Radio%20Module%202%20Datasheet.pdf')]
def fetch(item):
 name,url=item; row=dict(file=name,url=url,retrieved_utc=datetime.datetime.now(datetime.timezone.utc).isoformat())
 try:
  req=urllib.request.Request(url,headers={'User-Agent':'Mozilla/5.0'})
  with urllib.request.urlopen(req,timeout=55) as r: data=r.read(); row['final_url']=r.url
  if name.endswith('.pdf') and not data.startswith(b'%PDF-'): raise ValueError('Not a PDF')
  if name.endswith('.zip') and not data.startswith(b'PK'): raise ValueError('Not a ZIP')
  (root/name).write_bytes(data)
  if name.endswith('.zip'):
   with zipfile.ZipFile(root/name) as z:
    bad=z.testzip()
    if bad: raise ValueError('ZIP CRC failed: '+bad)
  row.update(status='ok',bytes=len(data),sha256=hashlib.sha256(data).hexdigest())
 except Exception as e: row.update(status='failed',error=str(e))
 return row
if __name__=='__main__':
 with concurrent.futures.ThreadPoolExecutor(max_workers=7) as pool: results=list(pool.map(fetch,items))
 (root/'download-manifest.json').write_text(json.dumps(results,indent=2,ensure_ascii=False),encoding='utf-8')
 print(json.dumps(results,indent=2,ensure_ascii=False))

 if any(row['status'] != 'ok' for row in results): raise SystemExit(1)
