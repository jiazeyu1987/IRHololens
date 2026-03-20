import pathlib
import sys
import unittest


CLIENT_DIR = pathlib.Path(__file__).resolve().parents[1]
if str(CLIENT_DIR) not in sys.path:
    sys.path.insert(0, str(CLIENT_DIR))

from control_client import ControlConnectionManager  # noqa: E402
from control_callback_service import ControlCallbackService  # noqa: E402
from control_orchestrator_service import ControlOrchestratorService  # noqa: E402
from file_inspection_service import FileInspectionService  # noqa: E402
from model_panel_service import ModelPanelService  # noqa: E402
from workflow_state_service import WorkflowStateService  # noqa: E402
from workflow_config import build_workflow_steps, workflow_status_text  # noqa: E402


class _DummyApp:
    pass


class ServiceSanityTests(unittest.TestCase):
    def test_control_client_req_id_increments(self):
        logs = []
        client = ControlConnectionManager(logs.append)
        self.assertEqual(client.next_request_id(), "py-000001")
        self.assertEqual(client.next_request_id(), "py-000002")
        self.assertEqual(client.next_request_id(), "py-000003")

    def test_workflow_config_has_18_steps(self):
        steps = build_workflow_steps()
        self.assertEqual(len(steps), 18)
        nos = [int(s["step_no"]) for s in steps]
        self.assertEqual(nos, list(range(1, 19)))

    def test_workflow_status_text_mapping(self):
        self.assertEqual(workflow_status_text("ready"), "待执行")
        self.assertEqual(workflow_status_text("done"), "已完成")
        self.assertEqual(workflow_status_text("unknown_status"), "unknown_status")

    def test_model_panel_alpha_percent_roundtrip(self):
        svc = ModelPanelService(_DummyApp())
        self.assertEqual(svc.alpha_to_percent(1.0), 100)
        self.assertEqual(svc.alpha_to_percent(0.3), 30)
        self.assertEqual(svc.alpha_to_percent(0.0), 0)
        self.assertEqual(svc.percent_to_alpha(100), 1.0)
        self.assertEqual(svc.percent_to_alpha(30), 0.3)
        self.assertEqual(svc.percent_to_alpha(0), 0.0)

    def test_file_inspection_service_constructs(self):
        svc = FileInspectionService(_DummyApp())
        self.assertIsNotNone(svc)

    def test_workflow_state_service_constructs(self):
        svc = WorkflowStateService(_DummyApp())
        self.assertIsNotNone(svc)

    def test_control_callback_service_constructs(self):
        app = _DummyApp()
        svc = ControlCallbackService(app)
        self.assertIsNotNone(svc)
        svc.bound_flag = True
        self.assertTrue(getattr(app, "bound_flag", False))

    def test_control_orchestrator_service_constructs(self):
        app = _DummyApp()
        svc = ControlOrchestratorService(app)
        self.assertIsNotNone(svc)
        svc.bound_flag2 = True
        self.assertTrue(getattr(app, "bound_flag2", False))


if __name__ == "__main__":
    unittest.main()
