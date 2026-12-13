import io
import tempfile
import threading
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from unittest.mock import patch
from django.core.files.uploadedfile import SimpleUploadedFile
from django.core.management import call_command
from django.db import close_old_connections
from django.test import Client, TestCase, TransactionTestCase, override_settings
from django.urls import reverse
from PIL import Image
from helpdesk import forms, services
from helpdesk.models import Attachment, Rating, Reply, Ticket, User


PASSWORD = "TeamTest2026!"
FAST_HASHERS = ["django.contrib.auth.hashers.MD5PasswordHasher"]


def picture(name="example.png", image_format="PNG"):
    stream = io.BytesIO()
    Image.new("RGB", (8, 8), "blue").save(stream, format=image_format)
    return SimpleUploadedFile(name, stream.getvalue(), content_type="image/png")


@override_settings(PASSWORD_HASHERS=FAST_HASHERS)
class WorkflowTests(TestCase):
    @classmethod
    def setUpTestData(cls):
        cls.admin = User.objects.create_user("admin", password=PASSWORD, display_name="管理员", role="admin")
        cls.agent = User.objects.create_user("agent", password=PASSWORD, display_name="甲", role="agent")
        cls.other_agent = User.objects.create_user("agent2", password=PASSWORD, display_name="乙", role="agent")
        cls.customer = User.objects.create_user("customer", password=PASSWORD, display_name="用户甲")
        cls.other_customer = User.objects.create_user("customer2", password=PASSWORD, display_name="用户乙")

    def setUp(self):
        self.media = tempfile.TemporaryDirectory(prefix="team-ticket-test-")
        self.settings_override = override_settings(MEDIA_ROOT=Path(self.media.name))
        self.settings_override.enable()
        self.addCleanup(self.settings_override.disable)
        self.addCleanup(self.media.cleanup)
        self.ticket = Ticket.objects.create(title="网络连接问题", description="无法打开课程平台", creator=self.customer)

    def url(self, name="ticket_detail"):
        return reverse(name, args=[self.ticket.pk])

    def act(self, user, action, **values):
        self.client.force_login(user)
        self.ticket.refresh_from_db()
        return self.client.post(self.url(), {"action": action, "version": self.ticket.version, **values})

    def test_login_normalization_errors_and_post_logout(self):
        response = self.client.post(reverse("login"), {"username": "CUSTOMER", "password": PASSWORD})
        self.assertRedirects(response, reverse("dashboard"))
        self.assertEqual(self.client.get(reverse("logout")).status_code, 405)
        self.client.post(reverse("logout"))
        self.assertEqual(self.client.get(reverse("dashboard")).status_code, 302)
        response = self.client.post(reverse("login"), {"username": "customer", "password": "wrong"})
        self.assertContains(response, "账号或密码不正确")

    def test_ticket_create_validates_required_fields_and_enums(self):
        self.client.force_login(self.customer)
        bad = self.client.post(reverse("ticket_create"), {"title": " ", "description": "x", "category": "fake", "priority": "fake"})
        self.assertEqual(bad.status_code, 200)
        self.assertEqual(Ticket.objects.count(), 1)
        good = self.client.post(reverse("ticket_create"), {"title": "账号问题", "description": "需要协助", "category": "account", "priority": "urgent", "creator": self.other_customer.pk, "owner": self.agent.pk})
        self.assertEqual(good.status_code, 302)
        ticket = Ticket.objects.exclude(pk=self.ticket.pk).get()
        self.assertEqual(ticket.creator, self.customer)
        self.assertIsNone(ticket.owner)
        self.assertEqual(ticket.status, "pending")
        self.assertTrue(ticket.number.startswith("TK-"))

    def test_other_customer_cannot_read_or_mutate_ticket(self):
        self.client.force_login(self.other_customer)
        self.assertEqual(self.client.get(self.url()).status_code, 404)
        self.assertEqual(self.client.post(self.url(), {"action": "claim", "version": 1}).status_code, 404)
        listing = self.client.get(reverse("ticket_list"))
        self.assertNotContains(listing, self.ticket.number)

    def test_regular_user_cannot_manage_members_or_claim(self):
        for name in ["account_list", "account_create", "ticket_manage"]:
            self.client.force_login(self.customer)
            self.assertEqual(self.client.get(reverse(name)).status_code, 403)
        self.assertEqual(self.act(self.customer, "claim").status_code, 403)
        self.client.force_login(self.agent)
        self.assertEqual(self.client.post(reverse("account_create"), {}).status_code, 403)

    def test_complete_workflow_reply_finish_and_rating(self):
        self.assertEqual(self.act(self.agent, "claim").status_code, 302)
        self.ticket.refresh_from_db()
        self.assertEqual((self.ticket.owner_id, self.ticket.status), (self.agent.pk, "processing"))
        self.assertEqual(self.act(self.agent, "reply", body="正在排查").status_code, 302)
        self.assertEqual(self.act(self.customer, "reply", body="补充信息").status_code, 302)
        self.assertEqual(self.act(self.agent, "priority", priority="urgent").status_code, 302)
        self.assertEqual(self.act(self.agent, "finish", body="网络已恢复").status_code, 302)
        self.ticket.refresh_from_db()
        self.assertEqual(self.ticket.status, "completed")
        self.assertIsNotNone(self.ticket.completed_at)
        self.assertEqual(self.ticket.replies.filter(kind="resolution").get().body, "网络已恢复")
        self.assertEqual(self.act(self.customer, "rate", score=1, comment="已解决，谢谢").status_code, 302)
        self.assertEqual(Rating.objects.get().score, 1)
        self.assertEqual(self.act(self.customer, "rate", score=0).status_code, 409)
        self.assertEqual(self.act(self.customer, "reply", body="禁止追加").status_code, 403)
        self.assertEqual(self.ticket.replies.count(), 3)

    def test_rating_requires_completion_and_creator(self):
        self.assertEqual(self.act(self.customer, "rate", score=1).status_code, 409)
        self.act(self.agent, "claim")
        self.act(self.agent, "finish", body="已解决")
        self.assertEqual(self.act(self.other_agent, "rate", score=1).status_code, 403)
        self.assertFalse(Rating.objects.exists())

    def test_other_agents_cannot_modify_assigned_ticket(self):
        self.act(self.agent, "claim")
        self.assertEqual(self.act(self.other_agent, "claim").status_code, 409)
        self.assertEqual(self.act(self.other_agent, "reply", body="不应保存").status_code, 403)
        self.assertEqual(self.act(self.other_agent, "finish", body="不应完成").status_code, 403)
        self.assertEqual(self.act(self.other_agent, "priority", priority="urgent").status_code, 403)
        self.assertFalse(Reply.objects.exists())

    def test_reassign_and_stale_updates_are_checked(self):
        self.act(self.agent, "claim")
        self.assertEqual(self.act(self.admin, "assign", owner=self.other_agent.pk).status_code, 302)
        self.assertEqual(self.act(self.agent, "reply", body="旧负责人").status_code, 403)
        self.assertEqual(self.act(self.other_agent, "reply", body="新负责人").status_code, 302)
        self.client.force_login(self.other_agent)
        response = self.client.post(self.url(), {"action": "priority", "version": 1, "priority": "urgent"})
        self.assertEqual(response.status_code, 409)
        self.assertEqual(self.ticket.replies.count(), 1)

    def test_finish_and_result_are_atomic(self):
        self.act(self.agent, "claim")
        with patch.object(Reply.objects, "create", side_effect=RuntimeError("simulated write failure")):
            with self.assertRaises(RuntimeError):
                services.finish_ticket(self.agent.pk, self.ticket.pk, {"version": 2, "body": "结果"})
        self.ticket.refresh_from_db()
        self.assertEqual(self.ticket.status, "processing")
        self.assertFalse(self.ticket.replies.exists())

    def test_screenshots_are_private_and_normalized(self):
        self.client.force_login(self.customer)
        response = self.client.post(reverse("ticket_create"), {"title": "截图问题", "description": "测试", "category": "other", "priority": "normal", "images": picture()})
        self.assertEqual(response.status_code, 302)
        image = Attachment.objects.get()
        image_url = reverse("attachment", args=[image.pk])
        first_response = self.client.get(image_url)
        self.assertEqual(first_response.status_code, 200)
        first_response.close()
        self.assertEqual(self.client.get("/media/" + image.file.name).status_code, 404)
        self.client.force_login(self.other_customer)
        self.assertEqual(self.client.get(image_url).status_code, 404)
        self.client.force_login(self.agent)
        response = self.client.get(image_url)
        self.assertEqual(response["Content-Type"], "image/png")
        self.assertEqual(response["X-Content-Type-Options"], "nosniff")
        response.close()

    def test_bad_and_excess_images_rejected(self):
        invalid = SimpleUploadedFile("fake.png", b"<script>bad</script>", content_type="image/png")
        form = forms.CreateTicketForm({"title": "test", "description": "test", "category": "other", "priority": "normal"}, {"images": [invalid]})
        self.assertFalse(form.is_valid())
        self.assertIn("images", form.errors)
        with self.assertRaisesMessage(Exception, "最多上传"):
            forms.ImagesField().clean([picture() for _ in range(4)])
        oversized = SimpleUploadedFile("big.png", b"0" * (5 * 1024 * 1024 + 1))
        with self.assertRaisesMessage(Exception, "不能超过"):
            forms.prepare_image(oversized)

    def test_uploaded_files_cleaned_on_database_failure(self):
        prepared = forms.prepare_image(picture())
        before = Ticket.objects.count()
        with patch.object(Attachment, "save", side_effect=RuntimeError("simulated failure")):
            with self.assertRaises(RuntimeError):
                services.create_ticket(self.customer.pk, {"title": "test", "description": "test", "category": "other", "priority": "normal", "images": [prepared]})
        self.assertEqual(Ticket.objects.count(), before)
        self.assertEqual([p for p in Path(self.media.name).rglob("*") if p.is_file()], [])

    def test_png_with_corrupt_checksum_is_a_form_error(self):
        data = bytearray(picture().read())
        chunk = data.index(b"IDAT")
        length = int.from_bytes(data[chunk - 4:chunk], "big")
        data[chunk + 4 + length] ^= 1
        self.client.force_login(self.customer)
        response = self.client.post(reverse("ticket_create"), {
            "title": "损坏截图", "description": "test", "category": "other", "priority": "normal",
            "images": SimpleUploadedFile("broken.png", bytes(data), content_type="image/png")})
        self.assertContains(response, "无法读取图片")
        self.assertEqual(Ticket.objects.count(), 1)

    def test_search_and_statistics_follow_visibility(self):
        Ticket.objects.create(title="乙的账号问题", description="other", creator=self.other_customer)
        self.client.force_login(self.customer)
        response = self.client.get(reverse("dashboard"))
        self.assertEqual(response.context["stats"][0][1], 1)
        self.assertEqual(self.client.get(reverse("ticket_list"), {"q": self.ticket.number}).context["page"].paginator.count, 1)
        self.client.force_login(self.agent)
        self.assertEqual(self.client.get(reverse("dashboard")).context["stats"][0][1], 2)
        self.assertEqual(self.client.get(reverse("ticket_manage"), {"q": "不存在"}).context["page"].paginator.count, 0)

    def test_account_create_edit_and_password_reset(self):
        self.client.force_login(self.admin)
        response = self.client.post(reverse("account_create"), {"username": "NEW", "display_name": "新人", "role": "agent", "is_active": "on", "password1": PASSWORD, "password2": PASSWORD})
        self.assertEqual(response.status_code, 302)
        target = User.objects.get(username="new")
        self.assertTrue(target.check_password(PASSWORD))
        session = Client()
        self.assertTrue(session.login(username="new", password=PASSWORD))
        response = self.client.post(reverse("account_edit", args=[target.pk]), {"display_name": "新名字", "role": "user", "is_active": "on", "auth_version": 0})
        self.assertEqual(response.status_code, 302)
        self.assertEqual(session.get(reverse("dashboard")).status_code, 302)
        target.refresh_from_db()
        response = self.client.post(reverse("account_password", args=[target.pk]), {"auth_version": target.auth_version, "password1": "ChangedTeam2026!", "password2": "ChangedTeam2026!"})
        self.assertEqual(response.status_code, 302)
        target.refresh_from_db()
        self.assertTrue(target.check_password("ChangedTeam2026!"))

    def test_deactivation_revokes_existing_session_permanently(self):
        session = Client()
        session.force_login(self.customer)
        self.client.force_login(self.admin)
        data = {"display_name": "用户甲", "role": "user", "auth_version": 0}
        self.assertEqual(self.client.post(reverse("account_edit", args=[self.customer.pk]), data).status_code, 302)
        self.assertEqual(session.get(reverse("dashboard")).status_code, 302)
        self.customer.refresh_from_db()
        data.update(is_active="on", auth_version=self.customer.auth_version)
        self.client.post(reverse("account_edit", args=[self.customer.pk]), data)
        self.assertEqual(session.get(reverse("dashboard")).status_code, 302)

    def test_admin_and_active_assignment_protections(self):
        self.client.force_login(self.admin)
        response = self.client.post(reverse("account_edit", args=[self.admin.pk]), {"display_name": "管理员", "role": "user", "auth_version": 0})
        self.assertEqual(response.status_code, 409)
        self.act(self.agent, "claim")
        self.client.force_login(self.admin)
        response = self.client.post(reverse("account_edit", args=[self.agent.pk]), {"display_name": "甲", "role": "user", "is_active": "on", "auth_version": 0})
        self.assertEqual(response.status_code, 409)
        self.agent.refresh_from_db()
        self.assertEqual(self.agent.role, "agent")

    def test_untouched_old_session_stays_revoked_after_role_restoration(self):
        old_session = Client()
        old_session.force_login(self.other_agent)
        services.edit_account(self.admin.pk, self.other_agent.pk, {
            "display_name": "乙", "role": "user", "is_active": True, "auth_version": 0})
        services.edit_account(self.admin.pk, self.other_agent.pk, {
            "display_name": "乙", "role": "agent", "is_active": True, "auth_version": 1})
        # The old cookie was never used while the role was lower: restoring the
        # role must not restore a potentially stolen session.
        self.assertEqual(old_session.get(reverse("dashboard")).status_code, 302)
        self.assertTrue(old_session.login(username="agent2", password=PASSWORD))

    def test_password_reset_revokes_an_active_session(self):
        old_session = Client()
        old_session.force_login(self.customer)
        services.edit_account(self.admin.pk, self.customer.pk, {
            "auth_version": 0, "password1": "ChangedTeam2026!"}, reset=True)
        self.assertEqual(old_session.get(reverse("dashboard")).status_code, 302)
        self.assertFalse(old_session.login(username="customer", password=PASSWORD))
        self.assertTrue(old_session.login(username="customer", password="ChangedTeam2026!"))

    def test_csrf_and_xss_handling(self):
        csrf_client = Client(enforce_csrf_checks=True)
        csrf_client.force_login(self.customer)
        self.assertEqual(csrf_client.post(reverse("ticket_create"), {}).status_code, 403)
        self.ticket.description = '<script>alert("xss")</script>'
        self.ticket.save()
        self.client.force_login(self.customer)
        response = self.client.get(self.url())
        self.assertContains(response, "&lt;script&gt;")
        self.assertNotContains(response, '<script>alert("xss")</script>')

    def test_templates_render_for_all_roles_and_private_cache(self):
        for user in [self.customer, self.agent, self.admin]:
            self.client.force_login(user)
            for url in [reverse("dashboard"), reverse("ticket_list"), reverse("ticket_create"), self.url()]:
                response = self.client.get(url)
                self.assertEqual(response.status_code, 200, url)
                self.assertIn("no-store", response["Cache-Control"])
        self.client.force_login(self.admin)
        for url in [reverse("account_list"), reverse("account_create"), reverse("account_edit", args=[self.customer.pk]), reverse("account_password", args=[self.customer.pk])]:
            self.assertEqual(self.client.get(url).status_code, 200)

    def test_demo_seed_preserves_existing_accounts(self):
        call_command("seed_demo", stdout=io.StringIO())
        before = Ticket.objects.count()
        demo = User.objects.get(username="demo_user")
        demo.set_password("ChangedDemo2026!")
        demo.save()
        call_command("seed_demo", stdout=io.StringIO())
        demo.refresh_from_db()
        self.assertTrue(demo.check_password("ChangedDemo2026!"))
        self.assertEqual(Ticket.objects.count(), before)


@override_settings(PASSWORD_HASHERS=FAST_HASHERS)
class ConcurrentClaimTests(TransactionTestCase):
    def test_two_people_cannot_claim_one_ticket(self):
        customer = User.objects.create_user("customer", password=PASSWORD)
        agents = [User.objects.create_user(f"agent{i}", password=PASSWORD, role="agent") for i in range(2)]
        ticket = Ticket.objects.create(title="并发接单", description="test", creator=customer)
        barrier = threading.Barrier(2)

        def claim(user_id):
            close_old_connections()
            try:
                barrier.wait(timeout=5)
                services.claim_ticket(user_id, ticket.pk, 1)
                return "claimed"
            except services.BusinessError:
                return "conflict"
            finally:
                close_old_connections()

        with ThreadPoolExecutor(max_workers=2) as executor:
            results = list(executor.map(claim, [agent.pk for agent in agents]))
        self.assertCountEqual(results, ["claimed", "conflict"])
        ticket.refresh_from_db()
        self.assertIn(ticket.owner_id, [agent.pk for agent in agents])
        self.assertEqual(ticket.version, 2)
