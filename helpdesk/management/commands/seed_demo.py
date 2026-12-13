from django.core.management.base import BaseCommand, CommandError
from django.db import transaction
from helpdesk.models import User
from helpdesk import services


class Command(BaseCommand):
    help = "Create local demonstration accounts and tickets, preserving existing data."

    def add_arguments(self, parser):
        parser.add_argument("--update-legacy-accounts", action="store_true",
            help="Explicitly rename old demo accounts and reset the three initial passwords, preserving ticket history.")

    @transaction.atomic
    def handle(self, *args, **options):
        people = [("admin", "小组管理员", "admin"), ("agent", "处理人员", "agent"),
                  ("user", "体验用户", "user")]
        names = [person[0] for person in people]
        existing = User.objects.filter(username__in=names + ["demo_" + name for name in names]).exists()
        if options["update_legacy_accounts"]:
            # Validate every collision before changing anything. Reuse the same
            # user IDs so tickets, replies, images and ratings keep their authors.
            targets = {}
            for name, _, _ in people:
                old = User.objects.filter(username="demo_" + name).first()
                current = User.objects.filter(username=name).first()
                if old and current:
                    raise CommandError(f"账号 {name} 与 demo_{name} 同时存在，请先人工核对；本次不做修改。")
                targets[name] = old or current
            users = {}
            for name, display, role in people:
                user = targets[name] or User(username=name, display_name=display)
                user.username, user.role, user.is_active = name, role, True
                user.set_password("123456")
                user.auth_version += 1
                user.save()
                users[name] = user
            self.stdout.write(self.style.SUCCESS("初始账号已更新：admin / agent / user，密码统一 123456；原用户 ID 和工单记录保留，旧会话失效。"))
            if existing:
                return
        elif existing:
            self.stdout.write("初始账号或旧演示账号已存在，保留现有账号、密码和工单，不重复初始化。")
            return
        else:
            # The user requested this simple password for the initial test accounts.
            # Normal account creation/reset continues to validate stronger passwords.
            users = {name: User.objects.create_user(name, password="123456", display_name=display, role=role)
                     for name, display, role in people}
        examples = [("校园网无法连接", "连接校园 Wi-Fi 后无法打开课程平台，已尝试重新连接。", "network", "urgent"),
                    ("课程平台账号需要重置", "忘记了课程平台密码，希望协助恢复登录。", "account", "normal"),
                    ("教室投影显示异常", "投影画面偏暗，请协助检查设备连接和显示设置。", "other", "low")]
        for index, (title, description, category, priority) in enumerate(examples):
            ticket = services.create_ticket(users["user"].pk, {"title": title, "description": description, "category": category, "priority": priority})
            if index:
                services.claim_ticket(users["agent"].pk, ticket.pk, ticket.version)
                ticket.refresh_from_db()
            if index == 2:
                services.finish_ticket(users["agent"].pk, ticket.pk, {"version": ticket.version, "body": "已重新连接设备并调整显示参数，画面恢复正常。"})
        self.stdout.write(self.style.SUCCESS("演示数据已创建。初始账号：admin / agent / user；密码统一 123456。仅用于测试。"))
