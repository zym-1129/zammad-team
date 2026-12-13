from django.core.management.base import BaseCommand
from django.db import transaction
from helpdesk.models import User
from helpdesk import services


class Command(BaseCommand):
    help = "Create local demonstration accounts and tickets, preserving existing data."

    @transaction.atomic
    def handle(self, *args, **options):
        people = [("demo_admin", "小组管理员", "admin"), ("demo_agent", "处理人员甲", "agent"),
                  ("demo_agent2", "处理人员乙", "agent"), ("demo_user", "体验用户甲", "user"),
                  ("demo_user2", "体验用户乙", "user")]
        if User.objects.filter(username__in=[person[0] for person in people]).exists():
            self.stdout.write("演示账号已存在，保留现有账号、密码和工单，不重复初始化。")
            return
        users = {name: User.objects.create_user(name, password="DemoTicket2026!", display_name=display, role=role)
                 for name, display, role in people}
        examples = [("校园网无法连接", "连接校园 Wi-Fi 后无法打开课程平台，已尝试重新连接。", "network", "urgent"),
                    ("课程平台账号需要重置", "忘记了课程平台密码，希望协助恢复登录。", "account", "normal"),
                    ("教室投影显示异常", "投影画面偏暗，请协助检查设备连接和显示设置。", "other", "low")]
        for index, (title, description, category, priority) in enumerate(examples):
            ticket = services.create_ticket(users["demo_user"].pk, {"title": title, "description": description, "category": category, "priority": priority})
            if index:
                services.claim_ticket(users["demo_agent"].pk, ticket.pk, ticket.version)
                ticket.refresh_from_db()
            if index == 2:
                services.finish_ticket(users["demo_agent"].pk, ticket.pk, {"version": ticket.version, "body": "已重新连接设备并调整显示参数，画面恢复正常。"})
        self.stdout.write(self.style.SUCCESS("演示数据已创建。账号：demo_admin / demo_agent / demo_agent2 / demo_user / demo_user2；统一演示密码：DemoTicket2026!。仅用于本地练习。"))
