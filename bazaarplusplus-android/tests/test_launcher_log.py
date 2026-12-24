from pathlib import Path
import sys
import unittest
from unittest.mock import patch

with patch.object(sys, "path", [str(Path(__file__).resolve().parents[1]), *sys.path]):
    from verify_launcher import missing_plugin_members


class LauncherLogTests(unittest.TestCase):
    def test_plugin_can_load_before_card_api_failure(self):
        failure = ("[BPP][Android] event=android.collection.tick_failed attempt=1 "
                   "exception=System.MissingMethodException: AssetLoader.GenerateUICard")
        self.assertEqual(missing_plugin_members("event=android.mod.loaded\n" + failure), [failure])

    def test_ignore_unrelated_engine_messages_and_success(self):
        log = "[Unity] TypeLoadException\nevent=android.collection.preview_ready"
        self.assertEqual(missing_plugin_members(log), [])
