from functools import wraps
from django.contrib import messages
from django.contrib.auth.decorators import login_required
from django.core.paginator import Paginator
from django.db.models import Q
from django.shortcuts import get_object_or_404, redirect, render
from django.views.decorators.http import require_http_methods
from helpdesk import forms, services
from helpdesk.models import User
from .tickets import business_error


def administrator(view):
    @login_required
    @wraps(view)
    def wrapped(request, *args, **kwargs):
        if request.user.role != "admin":
            return business_error(request, services.BusinessError("只有管理员可以管理账号。", 403))
        return view(request, *args, **kwargs)
    return wrapped


@administrator
def account_list(request):
    query = request.GET.get("q", "").strip()[:150]
    users = User.objects.order_by("username")
    if query:
        users = users.filter(Q(username__icontains=query) | Q(display_name__icontains=query))
    return render(request, "accounts/list.html", {"page": Paginator(users, 20).get_page(request.GET.get("page")), "query": query, "section": "accounts"})


@administrator
@require_http_methods(["GET", "POST"])
def account_create(request):
    form = forms.NewAccountForm(request.POST or None)
    if request.method == "POST" and form.is_valid():
        try:
            services.create_account(request.user.pk, form.cleaned_data)
        except services.BusinessError as error:
            return business_error(request, error)
        messages.success(request, "账号已创建，请将初始密码私下交给成员。")
        return redirect("account_list")
    return render(request, "accounts/form.html", {"form": form, "heading": "新增用户", "section": "accounts"})


@administrator
@require_http_methods(["GET", "POST"])
def account_edit(request, user_id, reset=False):
    target = get_object_or_404(User, pk=user_id)
    initial = {"display_name": target.display_name, "role": target.role, "is_active": target.is_active, "auth_version": target.auth_version}
    form_type = forms.ResetPasswordForm if reset else forms.EditAccountForm
    form = form_type(request.POST or None, initial=initial)
    if request.method == "POST" and form.is_valid():
        try:
            services.edit_account(request.user.pk, target.pk, form.cleaned_data, reset=reset)
        except services.BusinessError as error:
            return business_error(request, error)
        messages.success(request, "密码已重置，原登录会话已失效。" if reset else "用户信息已保存。角色或启用状态改变后，该用户需重新登录。")
        return redirect("account_list")
    return render(request, "accounts/form.html", {"form": form, "target": target,
        "heading": "重置密码" if reset else "编辑用户", "section": "accounts"})
