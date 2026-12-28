"""Возврат файла из снимка и описания действий для нейросети. Ничего не выполняется."""
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src"))


class RestoreScope(unittest.TestCase):
    def test_missing_unit_is_a_file_only_restore(self):
        from tropo import actions
        from tropo.base import Refused
        # Даже если путь похож на конфиг службы, без unit проверка не угадывает её имя.
        path = "/etc/cups/cupsd.conf"
        with patch.object(actions.snap, "find_file", return_value=(1, Path("/snapshot"))) as find:
            self.assertEqual(actions.check_restore({"path": path}), {"path": path})
            self.assertRaises(Refused, actions.check_restore, {"unit": "cups"})
        find.assert_called_once_with(path)

    def test_protected_path_not_relaxed(self):
        from tropo import actions
        from tropo.base import Refused
        with patch.object(actions.snap, "find_file") as find:
            self.assertRaises(Refused, actions.check_restore, {"path": "/etc/shadow"})
        find.assert_not_called()


class ActionDescriptions(unittest.TestCase):
    def test_restore_help_requires_unit_for_service_repair(self):
        from tropo import actions
        self.assertIn("BOTH the exact file path and its unit", actions.ALL["restore_file"].help)


if __name__ == "__main__":
    unittest.main()
