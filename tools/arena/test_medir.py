"""Pruebas de medir.py: un adaptador que no arranca, que muere, que se cuelga o que no escribe imagen nunca da «bien».

Uso: python -I tools/arena/test_medir.py
Los adaptadores de prueba son pequeños programas de Python lanzados con este mismo intérprete.
"""
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import medir  # noqa: E402

OBJETIVO = (120, 64, 215)


def ppm(ruta, color, lado=8):
    with open(ruta, "wb") as f:
        f.write(b"P6\n%d %d\n255\n" % (lado, lado) + bytes(color) * (lado * lado))


def adaptador(codigo):
    """Un adaptador falso. Recibe PDF LADO PREFIJO PAGINA como el de verdad."""
    return [sys.executable, "-I", "-c", codigo]


def escribe(color):
    return adaptador("import sys; open(sys.argv[3] + '_p1.ppm', 'wb').write(b'P6\\n4 4\\n255\\n' + bytes(%r) * 16)"
                     % (tuple(color),))


class MedirConforme(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.prefijo = os.path.join(self.tmp.name, "conf_prueba")
        # Una imagen vieja con el color justo: si alguien la leyera, saldría «bien».
        ppm(self.prefijo + "_p1.ppm", OBJETIVO)

    def tearDown(self):
        self.tmp.cleanup()

    def medir(self, cmd, limite=20):
        return medir.medir_conforme(cmd, "no_importa.pdf", 100, self.prefijo, OBJETIVO, limite)

    def test_un_adaptador_que_no_existe_es_un_error(self):
        r = self.medir([os.path.join(self.tmp.name, "no_existe.exe")])
        self.assertEqual("no_arranca", r["clase"])
        self.assertFalse(os.path.exists(self.prefijo + "_p1.ppm"))

    def test_un_adaptador_que_termina_sin_imagen_no_usa_la_vieja(self):
        self.assertEqual("sin_salida", self.medir(adaptador("pass"))["clase"])

    def test_un_adaptador_que_muere_al_arrancar_es_un_cierre(self):
        # 0xE0434352 es la salida de una excepción de .NET sin capturar, como la de un ensamblado que falta.
        self.assertEqual("cierre", self.medir(adaptador("import os; os._exit(-532462766)"))["clase"])

    def test_un_adaptador_colgado_es_un_cuelgue(self):
        self.assertEqual("cuelgue", self.medir(adaptador("import time; time.sleep(30)"), limite=1)["clase"])

    def test_una_imagen_nueva_se_compara_con_el_objetivo(self):
        self.assertEqual("bien", self.medir(escribe(OBJETIVO))["clase"])
        self.assertEqual("mal", self.medir(escribe((255, 255, 255)))["clase"])


if __name__ == "__main__":
    unittest.main()
