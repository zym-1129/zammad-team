import io
import uuid
import warnings
from dataclasses import dataclass
from django import forms
from django.contrib.auth.forms import AuthenticationForm
from django.contrib.auth.password_validation import validate_password
from django.core.exceptions import ValidationError
from PIL import Image, UnidentifiedImageError
from .models import Ticket, User


class StyledForm(forms.Form):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        for field in self.fields.values():
            if isinstance(field.widget, forms.HiddenInput):
                continue
            field.widget.attrs["class"] = "form-check-input" if isinstance(field.widget, forms.CheckboxInput) else "form-select" if isinstance(field.widget, forms.Select) else "form-control"


class LoginForm(AuthenticationForm):
    username = forms.CharField(label="账号", widget=forms.TextInput(attrs={"class": "form-control", "autofocus": True, "autocomplete": "username"}))
    password = forms.CharField(label="密码", widget=forms.PasswordInput(attrs={"class": "form-control", "autocomplete": "current-password"}))
    error_messages = {"invalid_login": "账号或密码不正确，或账号已停用。", "inactive": "账号或密码不正确，或账号已停用。"}

    def clean_username(self):
        return self.cleaned_data["username"].strip().lower()


@dataclass
class PreparedImage:
    data: bytes
    name: str
    original_name: str
    content_type: str


def prepare_image(upload):
    if upload.size > 5 * 1024 * 1024:
        raise ValidationError("每张截图不能超过 5 MB。")
    upload.seek(0)
    content = upload.read()
    try:
        with warnings.catch_warnings():
            warnings.simplefilter("error", Image.DecompressionBombWarning)
            with Image.open(io.BytesIO(content)) as image:
                image_format = image.format
                if image_format not in ("PNG", "JPEG") or image.width * image.height > 16_000_000:
                    raise ValidationError("请上传不超过 1600 万像素的 PNG 或 JPEG 图片。")
                image.verify()
            with Image.open(io.BytesIO(content)) as image:
                output = io.BytesIO()
                normalized = image.convert("RGB" if image_format == "JPEG" else "RGBA")
                normalized.save(output, format=image_format)
                data = output.getvalue()
        if len(data) > 5 * 1024 * 1024:
            raise ValidationError("图片处理后超过 5 MB，请压缩后再上传。")
    except (UnidentifiedImageError, OSError, ValueError, SyntaxError, Image.DecompressionBombError, Image.DecompressionBombWarning) as error:
        raise ValidationError("无法读取图片，请选择有效的 PNG 或 JPEG 文件。") from error
    suffix = "jpg" if image_format == "JPEG" else "png"
    return PreparedImage(data, f"{uuid.uuid4().hex}.{suffix}", upload.name.replace("\\", "/").rsplit("/", 1)[-1][:150], "image/jpeg" if suffix == "jpg" else "image/png")


class MultipleInput(forms.ClearableFileInput):
    allow_multiple_selected = True


class ImagesField(forms.FileField):
    def __init__(self, **kwargs):
        super().__init__(label="添加截图", required=False, widget=MultipleInput(attrs={"accept": "image/png,image/jpeg", "data-images": "true"}), **kwargs)

    def clean(self, data, initial=None):
        files = data if isinstance(data, (list, tuple)) else [data] if data else []
        if len(files) > 3:
            raise ValidationError("每次最多上传 3 张截图。")
        return [prepare_image(super(ImagesField, self).clean(file)) for file in files]


class CreateTicketForm(StyledForm):
    title = forms.CharField(label="标题", max_length=100)
    description = forms.CharField(label="问题描述", max_length=5000, widget=forms.Textarea(attrs={"rows": 7, "placeholder": "描述问题现象、发生时间，以及已经尝试的方法。"}))
    category = forms.ChoiceField(label="问题分类", choices=Ticket.Category.choices, initial=Ticket.Category.OTHER)
    priority = forms.ChoiceField(label="优先级", choices=Ticket.Priority.choices, initial=Ticket.Priority.NORMAL)
    images = ImagesField()


class VersionForm(StyledForm):
    version = forms.IntegerField(min_value=1, widget=forms.HiddenInput)


class ReplyForm(VersionForm):
    body = forms.CharField(label="回复内容", max_length=2000, required=False, widget=forms.Textarea(attrs={"rows": 4}))
    images = ImagesField()

    def clean(self):
        data = super().clean()
        if not data.get("body") and not data.get("images"):
            raise ValidationError("请填写回复或添加截图。")
        return data


class FinishForm(VersionForm):
    body = forms.CharField(label="处理结果", max_length=2000, widget=forms.Textarea(attrs={"rows": 3}))


class PriorityForm(VersionForm):
    priority = forms.ChoiceField(label="优先级", choices=Ticket.Priority.choices)


class AssignForm(VersionForm):
    owner = forms.ModelChoiceField(label="改派负责人", queryset=User.objects.none(), empty_label="请选择处理人员")

    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.fields["owner"].queryset = User.objects.filter(is_active=True, role__in=["agent", "admin"]).order_by("display_name", "username")


class RatingForm(StyledForm):
    score = forms.TypedChoiceField(label="本次处理是否满意？", choices=[("", "请选择"), (1, "满意"), (0, "不满意")], coerce=int)
    comment = forms.CharField(label="评价说明（可选）", required=False, max_length=500, widget=forms.Textarea(attrs={"rows": 3}))


class AccountFieldsForm(StyledForm):
    display_name = forms.CharField(label="姓名", max_length=50)
    role = forms.ChoiceField(label="角色", choices=User.Role.choices)
    is_active = forms.BooleanField(label="允许登录", required=False, initial=True)


class NewAccountForm(AccountFieldsForm):
    username = forms.CharField(label="账号", max_length=150, validators=User._meta.get_field("username").validators)
    password1 = forms.CharField(label="初始密码", max_length=128, widget=forms.PasswordInput)
    password2 = forms.CharField(label="确认初始密码", max_length=128, widget=forms.PasswordInput)
    field_order = ["username", "display_name", "role", "is_active", "password1", "password2"]

    def clean_username(self):
        value = self.cleaned_data["username"].strip().lower()
        if User.objects.filter(username=value).exists():
            raise ValidationError("这个账号已经存在，请更换。")
        return value

    def clean(self):
        data = super().clean()
        if data.get("password1") != data.get("password2"):
            self.add_error("password2", "两次密码不一致。")
        if data.get("password1"):
            try:
                validate_password(data["password1"])
            except ValidationError as error:
                self.add_error("password1", error)
        return data


class EditAccountForm(AccountFieldsForm):
    auth_version = forms.IntegerField(min_value=0, widget=forms.HiddenInput)


class ResetPasswordForm(StyledForm):
    auth_version = forms.IntegerField(min_value=0, widget=forms.HiddenInput)
    password1 = forms.CharField(label="新密码", max_length=128, widget=forms.PasswordInput)
    password2 = forms.CharField(label="确认新密码", max_length=128, widget=forms.PasswordInput)

    def clean(self):
        data = super().clean()
        if data.get("password1") != data.get("password2"):
            self.add_error("password2", "两次密码不一致。")
        if data.get("password1"):
            try:
                validate_password(data["password1"])
            except ValidationError as error:
                self.add_error("password1", error)
        return data
