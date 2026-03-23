def build_workflow_steps():
    manual_tip = "该步骤在 Slicer 侧完成，完成后点击“标记完成(人工)”。"
    return [
        {"step_no": 1, "title": "导入患者MRI数据", "description": manual_tip, "step_type": "manual"},
        {"step_no": 2, "title": "使用JF3识别F3点", "description": manual_tip, "step_type": "manual"},
        {"step_no": 3, "title": "使用BrainS分割皮肤模型", "description": manual_tip, "step_type": "manual"},
        {"step_no": 4, "title": "使用MRRegister分割脑Mask与脑模型", "description": manual_tip, "step_type": "manual"},
        {"step_no": 5, "title": "在皮肤上标记左眼/右眼/鼻尖/嘴角", "description": manual_tip, "step_type": "manual"},
        {"step_no": 6, "title": "在MRRegister中加载MNI模板", "description": manual_tip, "step_type": "manual"},
        {"step_no": 7, "title": "执行模板与脑Mask配准", "description": manual_tip, "step_type": "manual"},
        {"step_no": 8, "title": "将F3/皮肤/Mask/脑统一到MNI", "description": manual_tip, "step_type": "manual"},
        {"step_no": 9, "title": "导出皮肤与脑模型OBJ", "description": manual_tip, "step_type": "manual"},
        {"step_no": 10, "title": "导出F3与四个Mark点坐标", "description": manual_tip, "step_type": "manual"},
        {
            "step_no": 11,
            "title": "打开HoloLens并加载导出模型/点",
            "description": "执行本步将连接控制端并上传当前文件列表，然后自动同步模型列表。",
            "step_type": "action",
            "action_key": "step11",
        },
        {
            "step_no": 12,
            "title": "采集左眼/右眼/鼻尖/嘴角真实点",
            "description": "执行本步会同步“所需点数”和“控制点列表”。当控制点数量达到要求时自动通过。",
            "step_type": "action",
            "action_key": "step12",
        },
        {
            "step_no": 13,
            "title": "执行点对点刚体配准",
            "description": "执行本步将触发 register 并轮询配准质量，显示 OK 后自动通过。",
            "step_type": "action",
            "action_key": "step13",
        },
        {
            "step_no": 14,
            "title": "生成模拟反光球组",
            "description": "执行本步将触发 step14_spawn_mock_reflective_group，要求4球生成成功且至少完成一次运动更新。",
            "step_type": "action",
            "action_key": "step14",
        },
        {
            "step_no": 15,
            "title": "绑定头带参考并记录初始位姿",
            "description": "执行本步将调用 bind_head_reference(head_tool_id=mock_reflective_group)，并等待 head_reference_bound = true。",
            "step_type": "action",
            "action_key": "step15",
        },
        {
            "step_no": 16,
            "title": "启动头动跟踪并更新模型位姿",
            "description": "执行本步将调用 start_head_tracking(head_tool_id=mock_reflective_group)，并等待 head_tracking_enabled = true。",
            "step_type": "action",
            "action_key": "step16",
        },
        {
            "step_no": 17,
            "title": "将TMS探头对齐到F3目标位姿",
            "description": "该步骤为现场操作步骤，完成后点击“标记完成(人工)”。",
            "step_type": "manual",
        },
        {
            "step_no": 18,
            "title": "达到阈值后执行TMS治疗",
            "description": "执行本步将调用 tms_treat 阈值判定并触发虚拟治疗（无真实TMS设备时走模拟）。",
            "step_type": "action",
            "action_key": "step18",
        },
    ]


def workflow_initial_status(step):
    if step.get("step_type") == "pending_impl":
        return "pending_impl"
    return "ready"


def workflow_status_text(status):
    mapping = {
        "locked": "未解锁",
        "ready": "待执行",
        "running": "执行中",
        "done": "已完成",
        "blocked": "待处理",
        "pending_impl": "待实现",
    }
    return mapping.get(status, status)
