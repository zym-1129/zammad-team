import uuid
from django.contrib.auth.models import AbstractUser, UserManager as DjangoUserManager
from django.db import models
from django.db.models import Q
from django.utils.crypto import salted_hmac


class UserManager(DjangoUserManager):
    def create_superuser(self, username, email=None, password=None, **extra_fields):
        extra_fields["role"] = "admin"
        return super().create_superuser(username, email, password, **extra_fields)


class User(AbstractUser):
    class Role(models.TextChoices):
        USER = "user", "普通用户"
        AGENT = "agent", "处理人员"
        ADMIN = "admin", "管理员"

    display_name = models.CharField("姓名", max_length=50)
    role = models.CharField("角色", max_length=10, choices=Role.choices, default=Role.USER)
    auth_version = models.PositiveIntegerField(default=0)
    objects = UserManager()

    @property
    def is_operator(self):
        return self.role in (self.Role.AGENT, self.Role.ADMIN)

    def __str__(self):
        return self.display_name or self.username

    def save(self, *args, **kwargs):
        self.username = self.username.strip().lower()
        super().save(*args, **kwargs)

    def _get_session_auth_hash(self, secret=None):
        # Security edits invalidate every old session, even after a role is restored.
        return salted_hmac("helpdesk.User.session", f"{self.password}|{self.auth_version}",
                           secret=secret, algorithm="sha256").hexdigest()


def ticket_number():
    return "TK-" + uuid.uuid4().hex[:12].upper()


class Ticket(models.Model):
    class Status(models.TextChoices):
        PENDING = "pending", "待处理"
        PROCESSING = "processing", "处理中"
        COMPLETED = "completed", "已完成"

    class Category(models.TextChoices):
        ACCOUNT = "account", "账号问题"
        NETWORK = "network", "网络问题"
        OTHER = "other", "其他"

    class Priority(models.TextChoices):
        LOW = "low", "低"
        NORMAL = "normal", "普通"
        URGENT = "urgent", "紧急"

    number = models.CharField(max_length=15, unique=True, default=ticket_number, editable=False)
    title = models.CharField(max_length=100)
    description = models.TextField(max_length=5000)
    creator = models.ForeignKey(User, on_delete=models.PROTECT, related_name="submitted_tickets")
    owner = models.ForeignKey(User, null=True, blank=True, on_delete=models.PROTECT, related_name="assigned_tickets")
    category = models.CharField(max_length=10, choices=Category.choices, default=Category.OTHER)
    priority = models.CharField(max_length=10, choices=Priority.choices, default=Priority.NORMAL)
    status = models.CharField(max_length=12, choices=Status.choices, default=Status.PENDING)
    version = models.PositiveIntegerField(default=1)
    created_at = models.DateTimeField(auto_now_add=True)
    updated_at = models.DateTimeField(auto_now=True)
    completed_at = models.DateTimeField(null=True, blank=True)

    class Meta:
        ordering = ["-updated_at", "-id"]
        constraints = [
            models.CheckConstraint(condition=Q(status="pending", owner__isnull=True, completed_at__isnull=True)
                | Q(status="processing", owner__isnull=False, completed_at__isnull=True)
                | Q(status="completed", owner__isnull=False, completed_at__isnull=False), name="ticket_state_consistent"),
            models.CheckConstraint(condition=Q(category__in=["account", "network", "other"]), name="ticket_category_valid"),
            models.CheckConstraint(condition=Q(priority__in=["low", "normal", "urgent"]), name="ticket_priority_valid"),
        ]

    def __str__(self):
        return f"{self.number} {self.title}"


class Reply(models.Model):
    class Kind(models.TextChoices):
        NOTE = "note", "回复"
        RESOLUTION = "resolution", "处理结果"

    ticket = models.ForeignKey(Ticket, on_delete=models.CASCADE, related_name="replies")
    author = models.ForeignKey(User, on_delete=models.PROTECT)
    body = models.TextField(max_length=2000, blank=True)
    kind = models.CharField(max_length=12, choices=Kind.choices, default=Kind.NOTE)
    created_at = models.DateTimeField(auto_now_add=True)

    class Meta:
        ordering = ["created_at", "id"]


class Attachment(models.Model):
    ticket = models.ForeignKey(Ticket, on_delete=models.CASCADE, related_name="attachments")
    reply = models.ForeignKey(Reply, null=True, blank=True, on_delete=models.CASCADE, related_name="attachments")
    uploader = models.ForeignKey(User, on_delete=models.PROTECT)
    file = models.FileField(upload_to="screenshots/%Y/%m/")
    original_name = models.CharField(max_length=150)
    content_type = models.CharField(max_length=20)
    size = models.PositiveIntegerField()
    created_at = models.DateTimeField(auto_now_add=True)


class Rating(models.Model):
    ticket = models.OneToOneField(Ticket, on_delete=models.CASCADE, related_name="rating")
    author = models.ForeignKey(User, on_delete=models.PROTECT)
    score = models.PositiveSmallIntegerField(choices=[(1, "满意"), (0, "不满意")])
    comment = models.TextField(max_length=500, blank=True)
    created_at = models.DateTimeField(auto_now_add=True)

    class Meta:
        constraints = [models.CheckConstraint(condition=Q(score__in=[0, 1]), name="rating_score_valid")]
