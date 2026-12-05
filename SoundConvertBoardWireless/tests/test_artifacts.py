from pathlib import Path
import struct,sys,unittest
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'tools'))
from check_firmware import validate_uf2,BOARD,MARKER

class Artifacts(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.raw=(Path(__file__).resolve().parents[1]/'build-wireless/SoundConvertBoardWireless.uf2').read_bytes()
    def test_image(self):self.assertEqual(validate_uf2(self.raw,BOARD)['flash_bytes'],16777216)
    def test_board(self):
        with self.assertRaises(ValueError):validate_uf2(self.raw,'W5500-EVB-Pico2')
    def test_truncated(self):
        for amount in (1,256,512):
            with self.assertRaises(ValueError):validate_uf2(self.raw[:-amount],BOARD)
    def test_corruption(self):
        for offset,value in ((0,0),(8,0),(12,0x10ffc000),(16,257),(20,999999),(24,999999),(28,0xe48bff56),(508,0)):
            bad=bytearray(self.raw);struct.pack_into('<I',bad,offset,value)
            with self.assertRaises(ValueError):validate_uf2(bad,BOARD)
    def test_duplicate(self):
        bad=self.raw[:512]+self.raw[:512]+self.raw[1024:]
        with self.assertRaises(ValueError):validate_uf2(bad,BOARD)
    def test_marker(self):
        bad=bytearray(self.raw)
        blocks=sorted((struct.unpack_from('<I',bad,i+20)[0],i) for i in range(0,len(bad),512)
                      if struct.unpack_from('<I',bad,i+28)[0]==0xe48bff59)
        payload=b''.join(bad[i+32:i+288] for _,i in blocks)
        at=payload.index(MARKER)
        bad[blocks[at//256][1]+32+at%256]^=1
        with self.assertRaises(ValueError):validate_uf2(bad,BOARD)

if __name__=='__main__':unittest.main()
