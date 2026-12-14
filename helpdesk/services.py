import time
from contextlib import contextmanager
from functools import wraps
from django.core.files.base import ContentFile
from django.core.files.storage import default_storage
from django.db import IntegrityError, OperationalError, transaction
from django.db.models import F
from django.utils import timezone
from .models import Attachment, Rating, Reply, Ticket, User


class BusinessError(Exception):
    def __init__(self, message, status=409):
        self.message, self.status = message, status
        super().__init__(message)


def write_operation(function):
    @wraps(function)
    def wrapped(*args, **kwargs):
        for attempt in range(5):
            try:
                return function(*args, **kwargs)
            except OperationalError as error:
                if "locked" not in str(error).lower():
                    raise
                if attempt == 4:
                    raise BusinessError("系统正在保存其他修改，请刷新后重试。") from error
                time.sleep(0.05 * (attempt + 1))
    return wrapped


def actor(user_id, admin=False):
    user = User.objects.filter(pk=user_id, is_active=True).first()
    if not user or (admin and user.role != User.Role.ADMIN):
        raise BusinessError("你没有执行此操作的权限。", 403)
    return user


def visible_tickets(user):
    queryset = Ticket.objects.select_related("creator", "owner")
    return queryset if user.is_operator else queryset.filter(creator=user)


def get_ticket(user, ticket_id):
    ticket = visible_tickets(user).filter(pk=ticket_id).first()
    if ticket is None:
        raise BusinessError("找不到工单，或你没有查看权限。", 404)
    return ticket


def current_ticket(user, ticket_id, version):
    ticket = get_ticket(user, ticket_id)
    if ticket.version != version:
        raise BusinessError("工单已被更新，请刷新页面后重试。")
    return ticket


def can_reply(user, ticket):
    return ticket.status != Ticket.Status.COMPLETED and (
        user.role == User.Role.ADMIN or ticket.creator_id == user.pk
        or (user.is_operator and ticket.owner_id == user.pk))


def can_process(user, ticket):
    return user.is_operator and (user.role == User.Role.ADMIN or ticket.owner_id == user.pk)


def require_processor(user, ticket):
    if not can_process(user, ticket):
        raise BusinessError("只有当前负责人或管理员可以处理这张工单。", 403)
    if ticket.status != Ticket.Status.PROCESSING:
        raise BusinessError("只有处理中的工单可以执行此操作。")


def touch(ticket, **fields):
    ticket.version += 1
    for name, value in fields.items():
        setattr(ticket, name, value)
    ticket.save(update_fields=[*fields, "version", "updated_at"])


@contextmanager
def file_rollback():
    names = []
    try:
        yield names
    except Exception:
        for name in names:
            default_storage.delete(name)
        raise


def save_images(ticket, user, images, written, reply=None):
    for image in images:
        item = Attachment(ticket=ticket, reply=reply, uploader=user,
                          original_name=image.original_name, content_type=image.content_type, size=len(image.data))
        item.file.save(image.name, ContentFile(image.data), save=False)
        written.append(item.file.name)
        item.save()


@write_operation
def create_ticket(user_id, data):
    with file_rollback() as written, transaction.atomic():
        user = actor(user_id)
        ticket = Ticket.objects.create(creator=user, **{name: data[name] for name in ("title", "description", "category", "priority")})
        save_images(ticket, user, data.get("images", []), written)
        return ticket


@write_operation
def claim_ticket(user_id, ticket_id, version):
    with transaction.atomic():
        user = actor(user_id)
        if not user.is_operator:
            raise BusinessError("只有处理人员可以接单。", 403)
        ticket = get_ticket(user, ticket_id)
        if ticket.status != Ticket.Status.PENDING:
            raise BusinessError("该工单已被接单，请刷新查看负责人。")
        updated = Ticket.objects.filter(pk=ticket_id, status=Ticket.Status.PENDING, owner__isnull=True, version=version).update(
            owner=user, status=Ticket.Status.PROCESSING, version=F("version") + 1, updated_at=timezone.now())
        if not updated:
            raise BusinessError("工单已被更新，请刷新后重试。")


@write_operation
def add_reply(user_id, ticket_id, data):
    with file_rollback() as written, transaction.atomic():
        user = actor(user_id)
        ticket = current_ticket(user, ticket_id, data["version"])
        if not can_reply(user, ticket):
            raise BusinessError("当前状态或身份不允许回复这张工单。", 403)
        reply = Reply.objects.create(ticket=ticket, author=user, body=data.get("body", ""))
        save_images(ticket, user, data.get("images", []), written, reply)
        touch(ticket)


@write_operation
def finish_ticket(user_id, ticket_id, data):
    with transaction.atomic():
        user = actor(user_id)
        ticket = current_ticket(user, ticket_id, data["version"])
        require_processor(user, ticket)
        Reply.objects.create(ticket=ticket, author=user, body=data["body"], kind=Reply.Kind.RESOLUTION)
        touch(ticket, status=Ticket.Status.COMPLETED, completed_at=timezone.now())


@write_operation
def change_priority(user_id, ticket_id, data):
    with transaction.atomic():
        user = actor(user_id)
        ticket = current_ticket(user, ticket_id, data["version"])
        if not can_process(user, ticket):
            raise BusinessError("只有当前负责人或管理员可以修改优先级。", 403)
        if ticket.status == Ticket.Status.COMPLETED:
            raise BusinessError("已完成的工单不能再修改。")
        touch(ticket, priority=data["priority"])


@write_operation
def reassign_ticket(user_id, ticket_id, data):
    with transaction.atomic():
        user = actor(user_id, admin=True)
        ticket = current_ticket(user, ticket_id, data["version"])
        require_processor(user, ticket)
        owner = User.objects.filter(pk=data["owner"].pk, is_active=True, role__in=["agent", "admin"]).first()
        if not owner:
            raise BusinessError("请选择当前启用的处理人员。")
        touch(ticket, owner=owner)


@write_operation
def rate_ticket(user_id, ticket_id, data):
    with transaction.atomic():
        user = actor(user_id)
        ticket = get_ticket(user, ticket_id)
        if ticket.creator_id != user.pk:
            raise BusinessError("只有提出问题的人可以评价。", 403)
        if ticket.status != Ticket.Status.COMPLETED:
            raise BusinessError("工单完成后才能评价。")
        if Rating.objects.filter(ticket=ticket).exists():
            raise BusinessError("这张工单已经评价过了。")
        Rating.objects.create(ticket=ticket, author=user, score=data["score"], comment=data.get("comment", ""))


@write_operation
def create_account(user_id, data):
    with transaction.atomic():
        actor(user_id, admin=True)
        try:
            return User.objects.create_user(username=data["username"], password=data["password1"],
                display_name=data["display_name"], role=data["role"], is_active=data["is_active"])
        except IntegrityError as error:
            raise BusinessError("账号已存在，请更换后重试。") from error


@write_operation
def edit_account(user_id, target_id, data, reset=False):
    with transaction.atomic():
        administrator = actor(user_id, admin=True)
        target = User.objects.filter(pk=target_id).first()
        if not target:
            raise BusinessError("账号不存在。", 404)
        if target.auth_version != data["auth_version"]:
            raise BusinessError("账号权限已更新，请刷新后重试。")
        if reset:
            target.set_password(data["password1"])
            target.auth_version += 1
        else:
            role, active = data["role"], data["is_active"]
            if target.pk == administrator.pk and (not active or role != "admin"):
                raise BusinessError("不能停用自己或移除自己的管理员身份。")
            if target.role == "admin" and target.is_active and (not active or role != "admin"):
                if not User.objects.filter(role="admin", is_active=True).exclude(pk=target.pk).exists():
                    raise BusinessError("必须至少保留一位启用的管理员。")
            if (not active or role not in ["agent", "admin"]) and Ticket.objects.filter(owner=target, status="processing").exists():
                raise BusinessError("该成员还有处理中的工单，请先改派，再停用或修改角色。")
            if (target.role, target.is_active) != (role, active):
                target.auth_version += 1
            target.display_name, target.role, target.is_active = data["display_name"], role, active
            if role != "admin":
                target.is_staff = target.is_superuser = False
        target.save()
        return target
