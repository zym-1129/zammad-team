import io
from django.core.management import call_command, CommandError
from django.test import Client, TestCase, override_settings
from helpdesk import services
from helpdesk.models import Rating, Reply, Ticket, User


@override_settings(PASSWORD_HASHERS=["django.contrib.auth.hashers.MD5PasswordHasher"])
class InitialAccountsTests(TestCase):
    def seed(self, **options):
        call_command("seed_demo", stdout=io.StringIO(), **options)

    def test_fresh_accounts_login_and_repeat_preserves_changed_password(self):
        self.seed()
        self.assertEqual(User.objects.count(), 3)
        self.assertEqual(Ticket.objects.count(), 3)
        for username, role in [("admin", "admin"), ("agent", "agent"), ("user", "user")]:
            account = User.objects.get(username=username)
            self.assertEqual(account.role, role)
            self.assertTrue(Client().login(username=username, password="123456"))
            self.assertNotEqual(account.password, "123456")
        account = User.objects.get(username="user")
        account.set_password("ChangedTest2026!")
        account.save()
        self.seed()
        account.refresh_from_db()
        self.assertTrue(account.check_password("ChangedTest2026!"))
        self.assertEqual(Ticket.objects.count(), 3)

    def test_legacy_update_retains_ids_history_and_revokes_old_session(self):
        admin = User.objects.create_user("demo_admin", role="admin", password="OldTest2026!")
        agent = User.objects.create_user("demo_agent", role="agent", password="OldTest2026!")
        user = User.objects.create_user("demo_user", password="OldTest2026!")
        ticket = Ticket.objects.create(title="保留历史", description="test", creator=user)
        services.claim_ticket(agent.pk, ticket.pk, 1)
        services.finish_ticket(agent.pk, ticket.pk, {"version": 2, "body": "完成结果"})
        services.rate_ticket(user.pk, ticket.pk, {"score": 1, "comment": "历史评价"})
        old_session = Client()
        old_session.force_login(admin)
        self.seed(update_legacy_accounts=True)
        self.assertEqual(User.objects.get(username="admin").pk, admin.pk)
        self.assertEqual(User.objects.get(username="agent").pk, agent.pk)
        self.assertEqual(User.objects.get(username="user").pk, user.pk)
        ticket.refresh_from_db()
        self.assertEqual((ticket.creator_id, ticket.owner_id, ticket.status), (user.pk, agent.pk, "completed"))
        self.assertEqual(Reply.objects.get(ticket=ticket).author_id, agent.pk)
        self.assertEqual(Rating.objects.get(ticket=ticket).author_id, user.pk)
        self.assertEqual(Ticket.objects.count(), 1)
        self.assertEqual(old_session.get("/").status_code, 302)

    def test_default_seed_does_not_silently_update_legacy_accounts(self):
        old = User.objects.create_user("demo_admin", password="KeepThis2026!", role="admin")
        self.seed()
        old.refresh_from_db()
        self.assertEqual(old.username, "demo_admin")
        self.assertTrue(old.check_password("KeepThis2026!"))
        self.assertEqual(User.objects.count(), 1)

    def test_name_collision_aborts_all_account_updates(self):
        old_admin = User.objects.create_user("demo_admin", password="KeepThis2026!", role="admin")
        User.objects.create_user("demo_agent", password="KeepThis2026!", role="agent")
        User.objects.create_user("agent", password="OtherUser2026!")
        with self.assertRaises(CommandError):
            self.seed(update_legacy_accounts=True)
        old_admin.refresh_from_db()
        self.assertEqual(old_admin.username, "demo_admin")
        self.assertTrue(old_admin.check_password("KeepThis2026!"))
        self.assertFalse(User.objects.filter(username="admin").exists())
