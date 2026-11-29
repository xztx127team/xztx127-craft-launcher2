using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

/// <summary>200 bounded, offline tools. Inputs are data only; no filesystem, network or command execution.</summary>
internal static class AiExtendedTools
{
    internal static void Register(AiToolRegistry r)
    {
        r.Add("convert_kg_to_lb", "utility", "千克转换为磅", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") / 0.45359237));
        r.Add("convert_lb_to_kg", "utility", "磅转换为千克", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 0.45359237));
        r.Add("convert_ounce_to_gram", "utility", "常衡盎司转换为克", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 28.349523125));
        r.Add("convert_tonne_to_short_ton", "utility", "公吨转换为美制短吨", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") / 0.90718474));
        r.Add("convert_liter_to_us_gallon", "utility", "升转换为美制液体加仑", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") / 3.785411784));
        r.Add("convert_us_gallon_to_liter", "utility", "美制液体加仑转换为升", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 3.785411784));
        r.Add("convert_ml_to_us_fl_oz", "utility", "毫升转换为美制液体盎司", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") / 29.5735295625));
        r.Add("convert_cubic_meter_to_liter", "utility", "立方米转换为升", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 1000));
        r.Add("convert_square_meter_to_sqft", "utility", "平方米转换为平方英尺", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") / 0.09290304));
        r.Add("convert_hectare_to_acre", "utility", "公顷转换为英亩", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 10000 / 4046.8564224));
        r.Add("convert_kmh_to_mph", "utility", "千米每小时转换为英里每小时", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") / 1.609344));
        r.Add("convert_mph_to_kmh", "utility", "英里每小时转换为千米每小时", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 1.609344));
        r.Add("convert_knot_to_ms", "utility", "节转换为米每秒", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 1852 / 3600));
        r.Add("convert_psi_to_kpa", "utility", "磅力每平方英寸转换为千帕", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 6.894757293168));
        r.Add("convert_bar_to_psi", "utility", "巴转换为 PSI", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 14.503773773));
        r.Add("convert_atm_to_pa", "utility", "标准大气压转换为帕", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 101325));
        r.Add("convert_kwh_to_joule", "utility", "千瓦时转换为焦耳", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 3600000));
        r.Add("convert_kcal_to_kj", "utility", "千卡转换为千焦", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 4.184));
        r.Add("convert_hp_to_watt", "utility", "机械马力转换为瓦", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 745.69987158227));
        r.Add("convert_degree_to_radian", "utility", "角度转换为弧度", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * Math.PI / 180));
        r.Add("convert_radian_to_degree", "utility", "弧度转换为角度", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 180 / Math.PI));
        r.Add("convert_rpm_to_radsec", "utility", "每分钟转数转换为弧度每秒", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * Math.PI / 30));
        r.Add("convert_nm_to_ev", "utility", "光的真空波长（nm）转换为光子能量（eV）", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(1239.841984332 / Positive(N(a,"value"))));
        r.Add("convert_db_to_power_ratio", "utility", "分贝（功率比）转换为线性功率比", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(Math.Pow(10,N(a,"value") / 10)));
        r.Add("convert_power_ratio_to_db", "utility", "线性功率比转换为分贝", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(10 * Math.Log10(Positive(N(a,"value")))));
        r.Add("convert_mpg_to_l_per_100km", "utility", "美制 MPG 转换为每百公里升数", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(235.214583 / Positive(N(a,"value"))));
        r.Add("convert_l_per_100km_to_mpg", "utility", "每百公里升数转换为美制 MPG", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(235.214583 / Positive(N(a,"value"))));
        r.Add("convert_torque_nm_to_lbft", "utility", "牛米转换为磅力英尺", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") / 1.3558179483314));
        r.Add("convert_density_gcm3_to_kgm3", "utility", "克每立方厘米转换为千克每立方米", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") * 1000));
        r.Add("convert_bps_to_bytes_per_second", "utility", "比特每秒转换为字节每秒（不含协议开销）", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"value") / 8));
        r.Add("calc_triangle_area", "utility", "根据底和垂直高求三角形面积", "base:number height:number", AiToolScope.Pure,
            (c, a, ct) => J(Positive(N(a,"base"))*Positive(N(a,"height"))/2));
        r.Add("calc_triangle_heron", "utility", "根据三边长使用海伦公式求面积", "a:number b:number c:number", AiToolScope.Pure,
            (c, a, ct) => J(Heron(N(a,"a"),N(a,"b"),N(a,"c"))));
        r.Add("calc_circle_metrics", "utility", "根据半径求圆面积与周长", "radius:number", AiToolScope.Pure,
            (c, a, ct) => J(new { area=Math.PI*Sq(Nonnegative(N(a,"radius"))), circumference=2*Math.PI*N(a,"radius") }));
        r.Add("calc_sector_area", "utility", "根据半径和圆心角（度）求扇形面积", "radius:number degrees:number", AiToolScope.Pure,
            (c, a, ct) => J(Math.PI*Sq(Nonnegative(N(a,"radius")))*InRange(N(a,"degrees"),0,360)/360));
        r.Add("calc_sphere_metrics", "utility", "根据半径求球体表面积和体积", "radius:number", AiToolScope.Pure,
            (c, a, ct) => J(new { surface=4*Math.PI*Sq(Nonnegative(N(a,"radius"))), volume=4*Math.PI*Math.Pow(N(a,"radius"),3)/3 }));
        r.Add("calc_cylinder_metrics", "utility", "圆柱总体积与含上下底面的表面积", "radius:number height:number", AiToolScope.Pure,
            (c, a, ct) => J(new { volume=Math.PI*Sq(Nonnegative(N(a,"radius")))*Nonnegative(N(a,"height")), surface=2*Math.PI*N(a,"radius")*(N(a,"radius")+N(a,"height")) }));
        r.Add("calc_cone_volume", "utility", "圆锥体积", "radius:number height:number", AiToolScope.Pure,
            (c, a, ct) => J(Math.PI*Sq(Nonnegative(N(a,"radius")))*Nonnegative(N(a,"height"))/3));
        r.Add("calc_rectangular_prism", "utility", "长方体体积和表面积", "length:number width:number height:number", AiToolScope.Pure,
            (c, a, ct) => J(Box(N(a,"length"),N(a,"width"),N(a,"height"))));
        r.Add("calc_trapezoid_area", "utility", "梯形面积", "top:number bottom:number height:number", AiToolScope.Pure,
            (c, a, ct) => J((Nonnegative(N(a,"top"))+Nonnegative(N(a,"bottom")))*Nonnegative(N(a,"height"))/2));
        r.Add("calc_ellipse_area", "utility", "椭圆面积（两个半轴）", "a:number b:number", AiToolScope.Pure,
            (c, a, ct) => J(Math.PI*Nonnegative(N(a,"a"))*Nonnegative(N(a,"b"))));
        r.Add("calc_polygon_area", "utility", "鞋带公式计算简单多边形面积，点为 [[x,y],...]", "points:array", AiToolScope.Pure,
            (c, a, ct) => J(Polygon(a)));
        r.Add("calc_point_distance_2d", "utility", "两个二维坐标的欧氏距离", "x1:number y1:number x2:number y2:number", AiToolScope.Pure,
            (c, a, ct) => J(Math.Sqrt(Sq(N(a,"x2")-N(a,"x1"))+Sq(N(a,"y2")-N(a,"y1")))));
        r.Add("calc_point_distance_3d", "utility", "两个三维坐标的欧氏距离", "x1:number y1:number z1:number x2:number y2:number z2:number", AiToolScope.Pure,
            (c, a, ct) => J(Math.Sqrt(Sq(N(a,"x2")-N(a,"x1"))+Sq(N(a,"y2")-N(a,"y1"))+Sq(N(a,"z2")-N(a,"z1")))));
        r.Add("calc_line_midpoint", "utility", "两点的中点坐标", "x1:number y1:number x2:number y2:number", AiToolScope.Pure,
            (c, a, ct) => J(new { x=N(a,"x1")/2+N(a,"x2")/2, y=N(a,"y1")/2+N(a,"y2")/2 }));
        r.Add("calc_pythagoras", "utility", "根据两条直角边求斜边", "a:number b:number", AiToolScope.Pure,
            (c, a, ct) => J(Math.Sqrt(Sq(Nonnegative(N(a,"a")))+Sq(Nonnegative(N(a,"b"))))));
        r.Add("calc_quadratic_roots", "utility", "求一元二次方程 ax²+bx+c=0 的实根", "a:number b:number c:number", AiToolScope.Pure,
            (c, a, ct) => J(Roots(N(a,"a"),N(a,"b"),N(a,"c"))));
        r.Add("calc_linear_interpolation", "utility", "两个点之间插值，t=0 返回起点，t=1 返回终点", "start:number end:number t:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"start")*(1-N(a,"t"))+N(a,"end")*N(a,"t")));
        r.Add("calc_inverse_lerp", "utility", "求 value 在 start、end 中的相对比例", "start:number end:number value:number", AiToolScope.Pure,
            (c, a, ct) => J((N(a,"value")-N(a,"start"))/Nonzero(N(a,"end")-N(a,"start"))));
        r.Add("calc_arithmetic_series", "utility", "等差数列前 n 项之和", "first:number difference:number n:int", AiToolScope.Pure,
            (c, a, ct) => J(Count(a,"n",1000000)*(2*N(a,"first")+(I(a,"n")-1)*N(a,"difference"))/2));
        r.Add("calc_geometric_series", "utility", "等比数列前 n 项之和", "first:number ratio:number n:int", AiToolScope.Pure,
            (c, a, ct) => J(Geometric(N(a,"first"),N(a,"ratio"),Count(a,"n",1000000))));
        r.Add("calc_factorial", "utility", "计算 0–500 的阶乘，返回精确十进制字符串", "n:int", AiToolScope.Pure,
            (c, a, ct) => J(Factorial(I(a,"n"))));
        r.Add("calc_combinations", "utility", "计算从 n 项选 k 项的组合数（0≤k≤n≤1000）", "n:int k:int", AiToolScope.Pure,
            (c, a, ct) => J(Combinations(I(a,"n"),I(a,"k"))));
        r.Add("calc_permutations", "utility", "计算 n 项中选取 k 项的排列数（0≤k≤n≤1000）", "n:int k:int", AiToolScope.Pure,
            (c, a, ct) => J(Permutations(I(a,"n"),I(a,"k"))));
        r.Add("calc_prime_test", "utility", "判断 32 位非负整数是否为质数", "n:int", AiToolScope.Pure,
            (c, a, ct) => J(IsPrime(I(a,"n"))));
        r.Add("calc_prime_factors", "utility", "分解正 32 位整数的质因数", "n:int", AiToolScope.Pure,
            (c, a, ct) => J(PrimeFactors(I(a,"n"))));
        r.Add("calc_vector_dot", "utility", "等长数字向量的点积", "left:array right:array", AiToolScope.Pure,
            (c, a, ct) => J(Dot(Numbers(a,"left"),Numbers(a,"right"))));
        r.Add("calc_vector_cosine", "utility", "计算两个非零向量的余弦相似度", "left:array right:array", AiToolScope.Pure,
            (c, a, ct) => J(Cosine(Numbers(a,"left"),Numbers(a,"right"))));
        r.Add("calc_matrix2_determinant", "utility", "计算 2×2 矩阵 [[a,b],[c,d]] 行列式", "a:number b:number c:number d:number", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"a")*N(a,"d")-N(a,"b")*N(a,"c")));
        r.Add("calc_linear_system2", "utility", "求解 ax+by=e、cx+dy=f 的二元线性方程组", "a:number b:number c:number d:number e:number f:number", AiToolScope.Pure,
            (c, a, ct) => J(LinearSystem(a)));
        r.Add("calc_bearing", "utility", "从经纬度起点到终点的初始真方位角（度）", "lat1:number lon1:number lat2:number lon2:number", AiToolScope.Pure,
            (c, a, ct) => J(Bearing(a)));
        r.Add("stat_population_variance", "utility", "总体方差（除以 n）", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(Variance(Numbers(a,"values"),false)));
        r.Add("stat_sample_variance", "utility", "样本方差（除以 n−1）", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(Variance(Numbers(a,"values"),true)));
        r.Add("stat_range", "utility", "求最大值减最小值", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(Numbers(a,"values").Max()-Numbers(a,"values").Min()));
        r.Add("stat_mad", "utility", "求相对中位数的绝对偏差中位数 MAD", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(Mad(Numbers(a,"values"))));
        r.Add("stat_trimmed_mean", "utility", "两端各去除 fraction 比例后的均值", "values:array fraction:number", AiToolScope.Pure,
            (c, a, ct) => J(TrimMean(Numbers(a,"values"),N(a,"fraction"))));
        r.Add("stat_geometric_mean", "utility", "正数序列的几何平均值", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(Math.Exp(Numbers(a,"values").Average(x=>Math.Log(Positive(x))))));
        r.Add("stat_harmonic_mean", "utility", "正数序列的调和平均数", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(Harmonic(Numbers(a,"values"))));
        r.Add("stat_z_scores", "utility", "按总体标准差标准化各数值", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(ZScores(Numbers(a,"values"))));
        r.Add("stat_minmax_scale", "utility", "线性缩放到 0–1，常数数组映射到 0", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(MinMax(Numbers(a,"values"))));
        r.Add("stat_cumulative_sum", "utility", "计算序列累积和", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(Cumulative(Numbers(a,"values"))));
        r.Add("stat_first_difference", "utility", "计算相邻数值的后项减前项", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(Differences(Numbers(a,"values"))));
        r.Add("stat_pearson", "utility", "求两组等长数据的皮尔逊相关系数", "x:array y:array", AiToolScope.Pure,
            (c, a, ct) => J(Pearson(Numbers(a,"x"),Numbers(a,"y"))));
        r.Add("stat_covariance", "utility", "求两组等长数据的样本协方差", "x:array y:array", AiToolScope.Pure,
            (c, a, ct) => J(Covariance(Numbers(a,"x"),Numbers(a,"y"))));
        r.Add("stat_rmse", "utility", "计算真实值与预测值的均方根误差", "actual:array predicted:array", AiToolScope.Pure,
            (c, a, ct) => J(ErrorMetric(a,true)));
        r.Add("stat_mae", "utility", "计算真实值与预测值的平均绝对误差", "actual:array predicted:array", AiToolScope.Pure,
            (c, a, ct) => J(ErrorMetric(a,false)));
        r.Add("stat_iqr_outliers", "utility", "使用 1.5 倍四分位距规则查找异常数值", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(Outliers(Numbers(a,"values"))));
        r.Add("stat_frequency_numeric", "utility", "数值及出现次数，按次数降序", "values:array", AiToolScope.Pure,
            (c, a, ct) => J(Numbers(a,"values").GroupBy(x=>x).OrderByDescending(g=>g.Count()).ThenBy(g=>g.Key).Select(g=>new { value=g.Key,count=g.Count() }).ToArray()));
        r.Add("stat_exponential_smooth", "utility", "指数平滑，alpha 为 0–1", "values:array alpha:number", AiToolScope.Pure,
            (c, a, ct) => J(Smooth(Numbers(a,"values"),InRange(N(a,"alpha"),0,1))));
        r.Add("finance_compound_growth", "utility", "按每期利率（小数）及期数计算复利终值", "principal:number rate:number periods:int", AiToolScope.Pure,
            (c, a, ct) => J(N(a,"principal")*Math.Pow(1+InRange(N(a,"rate"),-1,100),Count(a,"periods",1000000,true))));
        r.Add("finance_cagr", "utility", "计算起止值和年数对应的复合年增长率（小数）", "start:number end:number years:number", AiToolScope.Pure,
            (c, a, ct) => J(Math.Pow(Nonnegative(N(a,"end"))/Positive(N(a,"start")),1/Positive(N(a,"years")))-1));
        r.Add("finance_loan_payment", "utility", "固定利率等额本息每月还款，年利率为小数", "principal:number annual_rate:number months:int", AiToolScope.Pure,
            (c, a, ct) => J(Loan(N(a,"principal"),N(a,"annual_rate"),Count(a,"months",1200))));
        r.Add("finance_break_even_units", "utility", "根据固定成本、售价、单位变动成本求整数保本销量", "fixed_cost:number price:number variable_cost:number", AiToolScope.Pure,
            (c, a, ct) => J(Math.Ceiling(Nonnegative(N(a,"fixed_cost"))/Positive(N(a,"price")-N(a,"variable_cost")))));
        r.Add("finance_gross_margin", "utility", "毛利额、毛利率（小数）与成本加价率", "revenue:number cost:number", AiToolScope.Pure,
            (c, a, ct) => J(Margins(N(a,"revenue"),N(a,"cost"))));
        r.Add("finance_discount_price", "utility", "给定原价及百分比折扣（0–100）求折后价格", "price:number percent:number", AiToolScope.Pure,
            (c, a, ct) => J(Nonnegative(N(a,"price"))*(1-InRange(N(a,"percent"),0,100)/100)));
        r.Add("finance_tax_inclusive", "utility", "根据未税金额和税率（小数）计算含税金额", "net:number rate:number", AiToolScope.Pure,
            (c, a, ct) => J(Nonnegative(N(a,"net"))*(1+Nonnegative(N(a,"rate")))));
        r.Add("finance_tax_exclusive", "utility", "根据含税金额和税率（小数）拆分税前金额与税额", "gross:number rate:number", AiToolScope.Pure,
            (c, a, ct) => J(Tax(N(a,"gross"),N(a,"rate"))));
        r.Add("finance_npv", "utility", "计算现金流净现值，数组首项为第 0 期、rate 为每期折现率", "cashflows:array rate:number", AiToolScope.Pure,
            (c, a, ct) => J(Npv(Numbers(a,"cashflows"),N(a,"rate"))));
        r.Add("estimate_download_seconds", "utility", "按文件字节数与有效比特/秒计算理想下载时间（秒）", "bytes:number bits_per_second:number", AiToolScope.Pure,
            (c, a, ct) => J(8*Nonnegative(N(a,"bytes"))/Positive(N(a,"bits_per_second"))));
        r.Add("estimate_video_size", "utility", "按秒数与总码率（比特/秒）估算视频字节数", "seconds:number bitrate:number", AiToolScope.Pure,
            (c, a, ct) => J(Nonnegative(N(a,"seconds"))*Nonnegative(N(a,"bitrate"))/8));
        r.Add("estimate_electricity_cost", "utility", "按瓦数、小时数与每千瓦时价格计算耗电量及费用", "watts:number hours:number price_per_kwh:number", AiToolScope.Pure,
            (c, a, ct) => J(Electricity(a)));
        r.Add("text_strip_html_tags", "utility", "移除形似 HTML 标签的文本并解码实体；不是完整 HTML 解析器", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(WebUtility.HtmlDecode(Regex.Replace(T(a,"text"),"<[^<>]*>","",RegexOptions.NonBacktracking))));
        r.Add("text_html_escape", "utility", "编码 HTML 文本特殊字符", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(WebUtility.HtmlEncode(T(a,"text"))));
        r.Add("text_html_unescape", "utility", "解码 HTML 字符实体", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(WebUtility.HtmlDecode(T(a,"text"))));
        r.Add("text_trim_ends", "utility", "移除整段文本首尾空白", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(T(a,"text").Trim()));
        r.Add("text_remove_empty_lines", "utility", "删除仅含空白的行，其余内容不改动", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(string.Join("\n",Lines(T(a,"text")).Where(x=>!string.IsNullOrWhiteSpace(x)))));
        r.Add("text_rotate_graphemes", "utility", "按 Unicode 字素循环左移指定数量", "text:string count:int", AiToolScope.Pure,
            (c, a, ct) => Txt(RotateText(T(a,"text"),I(a,"count"))));
        r.Add("text_prefix_before_first", "utility", "截取第一次出现的非空分隔符之前的文本，未匹配返回原文本", "text:string separator:string", AiToolScope.Pure,
            (c, a, ct) => Txt(BeforeFirst(T(a,"text"),T(a,"separator"))));
        r.Add("text_suffix_after_last", "utility", "截取最后一次出现的非空分隔符之后的文本，未匹配返回原文本", "text:string separator:string", AiToolScope.Pure,
            (c, a, ct) => Txt(AfterLast(T(a,"text"),T(a,"separator"))));
        r.Add("text_ensure_prefix", "utility", "若没有指定前缀则添加", "text:string prefix:string", AiToolScope.Pure,
            (c, a, ct) => Txt(T(a,"text").StartsWith(T(a,"prefix"),StringComparison.Ordinal)?T(a,"text"):T(a,"prefix")+T(a,"text")));
        r.Add("text_ensure_suffix", "utility", "若没有指定后缀则添加", "text:string suffix:string", AiToolScope.Pure,
            (c, a, ct) => Txt(T(a,"text").EndsWith(T(a,"suffix"),StringComparison.Ordinal)?T(a,"text"):T(a,"text")+T(a,"suffix")));
        r.Add("text_line_lengths", "utility", "返回前 512 行长度（UTF-16）", "text:string", AiToolScope.Pure,
            (c, a, ct) => J(Lines(T(a,"text")).Select(x=>x.Length).Take(512).ToArray()));
        r.Add("text_longest_lines", "utility", "按 UTF-16 长度返回最长的若干行和原始行号", "text:string limit:int", AiToolScope.Pure,
            (c, a, ct) => J(Lines(T(a,"text")).Select((x,i)=>new { line=i+1,length=x.Length,text=x }).OrderByDescending(x=>x.length).Take(Count(a,"limit",100)).ToArray()));
        r.Add("text_split_literal", "utility", "使用非空字面分隔符拆分文本，最多 512 段", "text:string separator:string", AiToolScope.Pure,
            (c, a, ct) => J(SplitText(T(a,"text"),T(a,"separator"))));
        r.Add("text_join_strings", "utility", "将字符串数组用指定分隔符连接", "items:array separator:string", AiToolScope.Pure,
            (c, a, ct) => Txt(string.Join(T(a,"separator"),Strings(a,"items"))));
        r.Add("text_remove_prefix", "utility", "若有指定字面前缀则移除一次", "text:string prefix:string", AiToolScope.Pure,
            (c, a, ct) => Txt(RemovePrefix(T(a,"text"),T(a,"prefix"))));
        r.Add("text_remove_suffix", "utility", "若有指定字面后缀则移除一次", "text:string suffix:string", AiToolScope.Pure,
            (c, a, ct) => Txt(RemoveSuffix(T(a,"text"),T(a,"suffix"))));
        r.Add("text_pad_left", "utility", "用空格将文本左侧补齐到指定 UTF-16 长度", "text:string width:int", AiToolScope.Pure,
            (c, a, ct) => Txt(T(a,"text").PadLeft(Count(a,"width",16384,true))));
        r.Add("text_pad_right", "utility", "用空格将文本右侧补齐到指定 UTF-16 长度", "text:string width:int", AiToolScope.Pure,
            (c, a, ct) => Txt(T(a,"text").PadRight(Count(a,"width",16384,true))));
        r.Add("text_ascii_only", "utility", "判断所有字符是否为 ASCII", "text:string", AiToolScope.Pure,
            (c, a, ct) => J(T(a,"text").All(char.IsAscii)));
        r.Add("text_remove_control_chars", "utility", "移除除换行、回车、制表符外的控制字符", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(new string(T(a,"text").Where(ch=>!char.IsControl(ch)||ch is '\n' or '\r' or '\t').ToArray())));
        r.Add("text_strip_diacritics", "utility", "移除 Unicode 非间距组合附标后恢复 NFC", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(StripDiacritics(T(a,"text"))));
        r.Add("text_title_case", "utility", "按 invariant 规则将英文等拉丁词转换为标题式大小写", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(CultureInfo.InvariantCulture.TextInfo.ToTitleCase(T(a,"text").ToLowerInvariant())));
        r.Add("text_to_snake_case", "utility", "将 ASCII 标识符词组分隔为小写下划线形式", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(string.Join("_",IdentifierWords(T(a,"text"))).ToLowerInvariant()));
        r.Add("text_to_kebab_case", "utility", "将 ASCII 标识符词组分隔为小写连字符形式", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(string.Join("-",IdentifierWords(T(a,"text"))).ToLowerInvariant()));
        r.Add("text_to_pascal_case", "utility", "将 ASCII 标识符词组变成 PascalCase", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(string.Concat(IdentifierWords(T(a,"text")).Select(Capitalize))));
        r.Add("text_to_camel_case", "utility", "将 ASCII 标识符词组变成 camelCase", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(CamelCase(T(a,"text"))));
        r.Add("text_character_frequency", "utility", "按 Unicode 码点统计字符频率，最多 256 项", "text:string", AiToolScope.Pure,
            (c, a, ct) => J(T(a,"text").EnumerateRunes().GroupBy(r=>r.Value).OrderByDescending(g=>g.Count()).Take(256).Select(g=>new { codepoint=g.Key,count=g.Count() }).ToArray()));
        r.Add("text_markdown_escape", "utility", "转义普通 Markdown 文本中的常用语法字符", "text:string", AiToolScope.Pure,
            (c, a, ct) => Txt(MarkdownEscape(T(a,"text"))));
        r.Add("text_markdown_task_counts", "utility", "统计 Markdown 任务列表中完成和未完成的条目，忽略围栏代码块", "text:string", AiToolScope.Pure,
            (c, a, ct) => J(TaskCounts(T(a,"text"))));
        r.Add("text_markdown_table", "utility", "将字符串矩阵格式化为 Markdown 表格，第一行为表头", "rows:array", AiToolScope.Pure,
            (c, a, ct) => Txt(MarkdownTable(a)));
        r.Add("array_reverse", "data", "反转 JSON 数组", "items:array", AiToolScope.Pure,
            (c, a, ct) => J(System.Linq.Enumerable.Reverse(Items(a,"items")).ToArray()));
        r.Add("array_take", "data", "取 JSON 数组前 n 项", "items:array count:int", AiToolScope.Pure,
            (c, a, ct) => J(Items(a,"items").Take(Count(a,"count",512,true)).ToArray()));
        r.Add("array_skip", "data", "跳过 JSON 数组前 n 项", "items:array count:int", AiToolScope.Pure,
            (c, a, ct) => J(Items(a,"items").Skip(Count(a,"count",512,true)).ToArray()));
        r.Add("array_slice", "data", "从零基下标开始取 n 项", "items:array start:int count:int", AiToolScope.Pure,
            (c, a, ct) => J(Items(a,"items").Skip(Count(a,"start",512,true)).Take(Count(a,"count",512,true)).ToArray()));
        r.Add("array_concat", "data", "按顺序拼接两个 JSON 数组", "left:array right:array", AiToolScope.Pure,
            (c, a, ct) => J(Items(a,"left").Concat(Items(a,"right")).ToArray()));
        r.Add("array_chunk", "data", "每 size 项切成一个子数组", "items:array size:int", AiToolScope.Pure,
            (c, a, ct) => J(Items(a,"items").Chunk(Count(a,"size",512)).ToArray()));
        r.Add("array_zip", "data", "按位置合并两个等长数组为 [left,right] 对", "left:array right:array", AiToolScope.Pure,
            (c, a, ct) => J(Zip(a)));
        r.Add("array_flatten_one", "data", "将一层子数组展开，非数组项保留", "items:array", AiToolScope.Pure,
            (c, a, ct) => J(FlattenOne(a)));
        r.Add("array_distinct_scalar", "data", "对标量数组去重，保留首次出现顺序（JSON 原文相等）", "items:array", AiToolScope.Pure,
            (c, a, ct) => J(Scalars(a,"items").DistinctBy(x=>x.GetRawText()).ToArray()));
        r.Add("array_union_scalar", "data", "求两个标量数组的并集（按 JSON 原文）", "left:array right:array", AiToolScope.Pure,
            (c, a, ct) => J(Scalars(a,"left").Concat(Scalars(a,"right")).DistinctBy(x=>x.GetRawText()).ToArray()));
        r.Add("array_intersection_scalar", "data", "求两个标量数组的交集，去重（按 JSON 原文）", "left:array right:array", AiToolScope.Pure,
            (c, a, ct) => J(SetOperation(a,true)));
        r.Add("array_difference_scalar", "data", "求仅存在于左侧的标量元素，去重（按 JSON 原文）", "left:array right:array", AiToolScope.Pure,
            (c, a, ct) => J(SetOperation(a,false)));
        r.Add("array_count_types", "data", "统计 JSON 数组元素按 JSON 类型的数量", "items:array", AiToolScope.Pure,
            (c, a, ct) => J(Items(a,"items").GroupBy(x=>x.ValueKind.ToString()).ToDictionary(g=>g.Key,g=>g.Count())));
        r.Add("array_sort_numbers", "data", "按数值升序排列数组", "items:array", AiToolScope.Pure,
            (c, a, ct) => J(Numbers(a,"items",true).OrderBy(x=>x).ToArray()));
        r.Add("array_sort_strings", "data", "按 ordinal 规则排序字符串数组", "items:array", AiToolScope.Pure,
            (c, a, ct) => J(Strings(a,"items").OrderBy(x=>x,StringComparer.Ordinal).ToArray()));
        r.Add("records_select_columns", "data", "仅保留记录数组中的指定字段", "records:array columns:array", AiToolScope.Pure,
            (c, a, ct) => J(SelectColumns(a)));
        r.Add("records_filter_equal", "data", "根据字段与标量 JSON 原文相等筛选记录，value_json 为序列化的标量", "records:array field:string value_json:string", AiToolScope.Pure,
            (c, a, ct) => J(FilterRecords(a)));
        r.Add("records_group_count", "data", "按记录中指定标量字段分组计数", "records:array field:string", AiToolScope.Pure,
            (c, a, ct) => J(GroupRecords(a)));
        r.Add("records_sort_number", "data", "按指定数字字段升序排列对象数组", "records:array field:string", AiToolScope.Pure,
            (c, a, ct) => J(Items(a,"records").OrderBy(x=>Numeric(x.GetProperty(T(a,"field")))).ToArray()));
        r.Add("records_column_values", "data", "提取每个记录中的同名字段，缺少字段时为 null", "records:array field:string", AiToolScope.Pure,
            (c, a, ct) => J(Items(a,"records").Select(x=>x.TryGetProperty(T(a,"field"),out var v)?(JsonElement?)v:null).ToArray()));
        r.Add("records_column_sum", "data", "累加记录中的指定数字字段", "records:array field:string", AiToolScope.Pure,
            (c, a, ct) => J(Items(a,"records").Sum(x=>Numeric(x.GetProperty(T(a,"field"))))));
        r.Add("records_column_mean", "data", "平均记录中的指定数字字段", "records:array field:string", AiToolScope.Pure,
            (c, a, ct) => J(Items(a,"records").Average(x=>Numeric(x.GetProperty(T(a,"field"))))));
        r.Add("object_remove_fields", "data", "删除 JSON 对象中列出的顶层字段", "value:object fields:array", AiToolScope.Pure,
            (c, a, ct) => J(SelectObject(a,false)));
        r.Add("object_keep_fields", "data", "只保留 JSON 对象中列出的顶层字段", "value:object fields:array", AiToolScope.Pure,
            (c, a, ct) => J(SelectObject(a,true)));
        r.Add("object_rename_field", "data", "重命名一个顶层字段，不覆盖已有字段", "value:object old:string new:string", AiToolScope.Pure,
            (c, a, ct) => J(RenameField(a)));
        r.Add("object_shallow_merge", "data", "合并两个 JSON 对象，右侧同名字段优先（非递归）", "left:object right:object", AiToolScope.Pure,
            (c, a, ct) => J(MergeObjects(a)));
        r.Add("object_to_pairs", "data", "转换为含 key、value 的键值对数组", "value:object", AiToolScope.Pure,
            (c, a, ct) => J(a.GetProperty("value").EnumerateObject().Select(x=>new { key=x.Name,value=x.Value }).ToArray()));
        r.Add("object_value_types", "data", "列出顶层字段及 JSON 数据类型", "value:object", AiToolScope.Pure,
            (c, a, ct) => J(a.GetProperty("value").EnumerateObject().Select(x=>new { key=x.Name,type=x.Value.ValueKind.ToString() }).ToArray()));
        r.Add("matrix_transpose", "data", "转置非空等宽 JSON 二维数组", "rows:array", AiToolScope.Pure,
            (c, a, ct) => J(Transpose(a)));
        r.Add("matrix_diagonal", "data", "提取方阵的主对角线元素", "rows:array", AiToolScope.Pure,
            (c, a, ct) => J(Diagonal(a)));
        r.Add("date_is_leap_year", "utility", "判断公历年份是否为闰年", "year:int", AiToolScope.Pure,
            (c, a, ct) => J(DateTime.IsLeapYear(I(a,"year"))));
        r.Add("date_days_in_month", "utility", "计算公历指定月的天数", "year:int month:int", AiToolScope.Pure,
            (c, a, ct) => J(DateTime.DaysInMonth(I(a,"year"),I(a,"month"))));
        r.Add("date_month_start", "utility", "返回指定 ISO 日期所在月的第一天", "date:string", AiToolScope.Pure,
            (c, a, ct) => J(D(new DateOnly(Date(a,"date").Year,Date(a,"date").Month,1))));
        r.Add("date_month_end", "utility", "返回指定 ISO 日期所在月的最后一天", "date:string", AiToolScope.Pure,
            (c, a, ct) => J(MonthEnd(Date(a,"date"))));
        r.Add("date_year_start", "utility", "返回指定 ISO 日期所在年份的第一天", "date:string", AiToolScope.Pure,
            (c, a, ct) => J(D(new DateOnly(Date(a,"date").Year,1,1))));
        r.Add("date_year_end", "utility", "返回指定 ISO 日期所在年份的最后一天", "date:string", AiToolScope.Pure,
            (c, a, ct) => J(D(new DateOnly(Date(a,"date").Year,12,31))));
        r.Add("date_quarter", "utility", "返回日期的公历季度 1–4", "date:string", AiToolScope.Pure,
            (c, a, ct) => J((Date(a,"date").Month-1)/3+1));
        r.Add("date_day_of_year", "utility", "返回日期为当年第几天（从 1 起）", "date:string", AiToolScope.Pure,
            (c, a, ct) => J(Date(a,"date").DayOfYear));
        r.Add("date_add_months", "utility", "ISO 日期加减整数月，必要时截到月末", "date:string months:int", AiToolScope.Pure,
            (c, a, ct) => J(D(Date(a,"date").AddMonths(I(a,"months")))));
        r.Add("date_add_years", "utility", "ISO 日期加减整数年，闰日必要时截到月末", "date:string years:int", AiToolScope.Pure,
            (c, a, ct) => J(D(Date(a,"date").AddYears(I(a,"years")))));
        r.Add("date_week_start_monday", "utility", "返回日期所在周的星期一", "date:string", AiToolScope.Pure,
            (c, a, ct) => J(D(Date(a,"date").AddDays(-((int)Date(a,"date").DayOfWeek+6)%7))));
        r.Add("date_week_end_sunday", "utility", "返回日期所在周的星期日", "date:string", AiToolScope.Pure,
            (c, a, ct) => J(D(Date(a,"date").AddDays(6-((int)Date(a,"date").DayOfWeek+6)%7))));
        r.Add("date_business_days", "utility", "计算闭区间内周一至周五的天数，不排除法定假日", "start:string end:string", AiToolScope.Pure,
            (c, a, ct) => J(BusinessDays(Date(a,"start"),Date(a,"end"))));
        r.Add("date_add_weekdays", "utility", "从起始日后/前增加指定工作日（只排除周末）", "date:string days:int", AiToolScope.Pure,
            (c, a, ct) => J(D(AddWeekdays(Date(a,"date"),I(a,"days")))));
        r.Add("date_list_weekdays", "utility", "列出闭区间内星期一至星期五日期，最多 366 天范围", "start:string end:string", AiToolScope.Pure,
            (c, a, ct) => J(ListDates(Date(a,"start"),Date(a,"end"),true)));
        r.Add("date_list_all", "utility", "列出日期闭区间，最多 366 天范围", "start:string end:string", AiToolScope.Pure,
            (c, a, ct) => J(ListDates(Date(a,"start"),Date(a,"end"),false)));
        r.Add("date_age_years", "utility", "根据出生日期与参考日期计算已满周岁", "birth:string as_of:string", AiToolScope.Pure,
            (c, a, ct) => J(Age(Date(a,"birth"),Date(a,"as_of"))));
        r.Add("time_hms_to_seconds", "utility", "时、分、秒转换为总秒数，小时可大于 23", "hours:int minutes:int seconds:int", AiToolScope.Pure,
            (c, a, ct) => J(Hms(a)));
        r.Add("time_seconds_to_hms", "utility", "非负整数秒转换为总小时、分钟、秒", "seconds:int", AiToolScope.Pure,
            (c, a, ct) => J(SecondsHms(I(a,"seconds"))));
        r.Add("time_convert_offset", "utility", "带明确偏移或 Z 的 ISO 时间转换到指定 UTC 偏移（分钟）", "timestamp:string offset_minutes:int", AiToolScope.Pure,
            (c, a, ct) => J(OffsetTime(a)));
        r.Add("mc_plan_chunk_coordinates", "minecraft", "根据方块 X/Z 计算区块坐标及区块内局部坐标（负坐标正确）", "x:int z:int", AiToolScope.Pure,
            (c, a, ct) => J(ChunkCoordinates(I(a,"x"),I(a,"z"))));
        r.Add("mc_plan_chunk_bounds", "minecraft", "区块坐标转换为包含的方块 X/Z 边界", "chunk_x:int chunk_z:int", AiToolScope.Pure,
            (c, a, ct) => J(ChunkBounds(I(a,"chunk_x"),I(a,"chunk_z"))));
        r.Add("mc_plan_region_coordinates", "minecraft", "根据区块坐标求 Anvil 区域文件坐标与局部区块", "chunk_x:int chunk_z:int", AiToolScope.Pure,
            (c, a, ct) => J(RegionCoordinates(I(a,"chunk_x"),I(a,"chunk_z"))));
        r.Add("mc_plan_overworld_to_nether", "minecraft", "按 8:1 比例计算主世界 X/Z 对应下界 X/Z（不保证传送门位置）", "x:number z:number", AiToolScope.Pure,
            (c, a, ct) => J(new { x=N(a,"x")/8,z=N(a,"z")/8 }));
        r.Add("mc_plan_nether_to_overworld", "minecraft", "按 1:8 比例计算下界 X/Z 对应主世界 X/Z", "x:number z:number", AiToolScope.Pure,
            (c, a, ct) => J(new { x=N(a,"x")*8,z=N(a,"z")*8 }));
        r.Add("mc_plan_fill_volume", "minecraft", "闭区间长方体内的方块数量，含两端（精确整数字符串）", "x1:int y1:int z1:int x2:int y2:int z2:int", AiToolScope.Pure,
            (c, a, ct) => J(BlockVolume(a,false)));
        r.Add("mc_plan_hollow_volume", "minecraft", "空心长方体外壳方块数量，含上下表面（精确整数字符串）", "x1:int y1:int z1:int x2:int y2:int z2:int", AiToolScope.Pure,
            (c, a, ct) => J(BlockVolume(a,true)));
        r.Add("mc_plan_stack_count", "minecraft", "将物品数量换算成满组数、余数及总槽位", "count:int stack_size:int", AiToolScope.Pure,
            (c, a, ct) => J(Stacks(a)));
        r.Add("mc_plan_container_capacity", "minecraft", "根据容器数量、每容器槽位、每组物品数计算容量", "containers:int slots:int stack_size:int", AiToolScope.Pure,
            (c, a, ct) => J(Capacity(a)));
        r.Add("mc_plan_crafting_batches", "minecraft", "按所需数量与每次产出求合成次数及多余产出", "needed:int output_per_craft:int", AiToolScope.Pure,
            (c, a, ct) => J(Batches(a)));
        r.Add("mc_plan_smelting_fuel", "minecraft", "按每个燃料可烧炼的物品数量估算最少燃料", "items:int items_per_fuel:number", AiToolScope.Pure,
            (c, a, ct) => J(Math.Ceiling(Count(a,"items",int.MaxValue,true)/Positive(N(a,"items_per_fuel")))));
        r.Add("mc_plan_smelting_time", "minecraft", "按每件耗时 tick、炉子数及实际 TPS 估算并行烧炼秒数", "items:int furnaces:int ticks_per_item:int tps:number", AiToolScope.Pure,
            (c, a, ct) => J(Math.Ceiling((double)Count(a,"items",int.MaxValue,true)/Count(a,"furnaces",100000))*Count(a,"ticks_per_item",100000)/Positive(N(a,"tps"))));
        r.Add("mc_plan_ticks_to_seconds", "minecraft", "按实际 TPS 将游戏 tick 转成现实秒数", "ticks:number tps:number", AiToolScope.Pure,
            (c, a, ct) => J(Nonnegative(N(a,"ticks"))/Positive(N(a,"tps"))));
        r.Add("mc_plan_seconds_to_ticks", "minecraft", "按实际 TPS 将现实秒数转成游戏 tick（可为小数）", "seconds:number tps:number", AiToolScope.Pure,
            (c, a, ct) => J(Nonnegative(N(a,"seconds"))*Positive(N(a,"tps"))));
        r.Add("mc_plan_time_of_day", "minecraft", "将一天内 tick（0–23999，0=06:00）换算为游戏钟表时间", "ticks:int", AiToolScope.Pure,
            (c, a, ct) => J(McTime(I(a,"ticks"))));
        r.Add("mc_plan_xp_total", "minecraft", "Java 版达到指定经验等级所需累计经验值（不计当前进度）", "level:int", AiToolScope.Pure,
            (c, a, ct) => J(XpTotal(I(a,"level"))));
        r.Add("mc_plan_xp_next", "minecraft", "Java 版指定等级升到下一等级需要的经验值", "level:int", AiToolScope.Pure,
            (c, a, ct) => J(XpTotal(Count(a,"level",999999,true)+1)-XpTotal(I(a,"level"))));
        r.Add("mc_plan_xp_level", "minecraft", "Java 版给定累计经验点反推等级和本级剩余点数", "xp:int", AiToolScope.Pure,
            (c, a, ct) => J(XpLevel(I(a,"xp"))));
        r.Add("mc_plan_view_square", "minecraft", "以玩家区块为中心、半径 r 的理论正方形区块数量（非实际加载保证）", "radius:int", AiToolScope.Pure,
            (c, a, ct) => J(Sq(2*Count(a,"radius",1024,true)+1)));
        r.Add("mc_plan_travel_time", "minecraft", "按方块距离与给定速度（方块/秒）估算移动时间", "blocks:number speed:number", AiToolScope.Pure,
            (c, a, ct) => J(Nonnegative(N(a,"blocks"))/Positive(N(a,"speed"))));
        r.Add("net_ipv4_to_uint", "utility", "IPv4 点分十进制转换成无符号 32 位整数", "ip:string", AiToolScope.Pure,
            (c, a, ct) => J(Ipv4(T(a,"ip"))));
        r.Add("net_uint_to_ipv4", "utility", "0–4294967295 的整数转换为 IPv4 地址", "value:number", AiToolScope.Pure,
            (c, a, ct) => J(UintIp(N(a,"value"))));
        r.Add("net_ipv4_subnet", "utility", "计算 IPv4/CIDR 网络、广播地址、总地址数及常规可用主机数", "cidr:string", AiToolScope.Pure,
            (c, a, ct) => J(Subnet(T(a,"cidr"))));
        r.Add("net_ipv4_contains", "utility", "检查 IPv4 地址是否在指定 IPv4/CIDR 网段内", "ip:string cidr:string", AiToolScope.Pure,
            (c, a, ct) => J(SubnetContains(T(a,"ip"),T(a,"cidr"))));
        r.Add("net_ipv6_canonical", "utility", "将 IPv6 地址规范化（仅本地解析，不访问网络）", "ip:string", AiToolScope.Pure,
            (c, a, ct) => J(CanonicalV6(T(a,"ip"))));
        r.Add("net_uri_parts", "utility", "解析绝对 URI 的 scheme、host、port、path、query、fragment，不访问网络", "uri:string", AiToolScope.Pure,
            (c, a, ct) => J(UriParts(T(a,"uri"))));
        r.Add("net_query_decode", "utility", "解析 URL 查询字符串为键值对列表，保留重复键", "query:string", AiToolScope.Pure,
            (c, a, ct) => J(QueryPairs(T(a,"query"))));
        r.Add("net_query_encode", "utility", "将 JSON 对象的字符串值编码为 URL 查询字符串", "values:object", AiToolScope.Pure,
            (c, a, ct) => J(QueryEncode(a)));
        r.Add("id_guid_parse", "utility", "解析 GUID 并给出规范 D 格式和无连字符 N 格式", "value:string", AiToolScope.Pure,
            (c, a, ct) => J(GuidFormats(T(a,"value"))));
        r.Add("net_http_status_class", "utility", "按 HTTP 状态码返回 1xx–5xx 大类", "code:int", AiToolScope.Pure,
            (c, a, ct) => J(HttpStatus(I(a,"code"))));
    }

    // Shared bounded input helpers. Registry validates top-level names and types first.
    private static AiToolResult J(object? value) => AiToolResult.Json(value);
    private static AiToolResult Txt(string value) => value.Length <= 48000
        ? AiToolResult.Text(value) : throw new ArgumentException("文本结果超过 48000 字符，请缩小输入范围。");
    private static string T(JsonElement a, string key) => StringValue(a.GetProperty(key));
    private static string StringValue(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.String) throw new ArgumentException("需要字符串。");
        var text = v.GetString()!;
        return text.Length <= 16384 ? text : throw new ArgumentException("单项文本最多 16384 字符。");
    }
    private static double N(JsonElement a, string key) => Numeric(a.GetProperty(key));
    private static double Numeric(JsonElement v) => v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && double.IsFinite(n)
        ? n : throw new ArgumentException("需要有限数值。");
    private static int I(JsonElement a, string key) => a.GetProperty(key).GetInt32();
    private static int Count(JsonElement a, string key, int max, bool allowZero = false) => RangeInt(I(a,key), allowZero ? 0 : 1, max);
    private static int RangeInt(int n, int min, int max) => n >= min && n <= max ? n : throw new ArgumentException($"整数须在 {min}～{max} 之间。");
    private static double InRange(double n, double min, double max) => n >= min && n <= max ? n : throw new ArgumentException($"数值须在 {min}～{max} 之间。");
    private static double Positive(double x) => x > 0 ? x : throw new ArgumentException("数值须大于零。");
    private static double Nonnegative(double x) => x >= 0 ? x : throw new ArgumentException("数值不能为负。");
    private static double Nonzero(double x) => x != 0 ? x : throw new ArgumentException("分母不能为零。");
    private static double Sq(double x) => x * x;
    private static JsonElement[] Items(JsonElement a, string key) => ArrayItems(a.GetProperty(key));
    private static JsonElement[] ArrayItems(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Array || a.GetArrayLength() > 512) throw new ArgumentException("需要至多 512 项的数组。");
        return a.EnumerateArray().ToArray();
    }
    private static double[] Numbers(JsonElement a, string key, bool empty = false)
    {
        var items = Items(a,key);
        if (!empty && items.Length == 0) throw new ArgumentException("数字数组不能为空。");
        return items.Select(Numeric).ToArray();
    }
    private static string[] Strings(JsonElement a, string key) => Items(a,key).Select(StringValue).ToArray();
    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');
    private static void EqualLength(Array x, Array y) { if (x.Length != y.Length) throw new ArgumentException("两个数组长度必须相同。"); }
    private static void Require(bool ok, string message) { if (!ok) throw new ArgumentException(message); }

    private static double Heron(double a, double b, double c)
    {
        Positive(a); Positive(b); Positive(c);
        Require(a+b>c && a+c>b && b+c>a,"三边不能构成非退化三角形。");
        var s=a/2+b/2+c/2; return Math.Sqrt(s*(s-a)*(s-b)*(s-c));
    }
    private static object Box(double l, double w, double h)
    {
        Nonnegative(l); Nonnegative(w); Nonnegative(h);
        return new { volume=l*w*h,surface=2*(l*w+w*h+l*h) };
    }
    private static double Polygon(JsonElement a)
    {
        var points=Items(a,"points").Select(p=>ArrayItems(p).Select(Numeric).ToArray()).ToArray();
        Require(points.Length>=3 && points.All(x=>x.Length==2),"至少三个二维顶点。");
        double sum=0; for(int i=0;i<points.Length;i++) { var p=points[i]; var q=points[(i+1)%points.Length]; sum+=p[0]*q[1]-p[1]*q[0]; }
        return Math.Abs(sum)/2;
    }
    private static object Roots(double a, double b, double c)
    {
        Nonzero(a);
        var scale=Math.Max(Math.Abs(a),Math.Max(Math.Abs(b),Math.Abs(c)));
        a/=scale; b/=scale; c/=scale;
        double d=b*b-4*a*c;
        if(d<0) return new { discriminant_sign=-1,roots=Array.Empty<double>() };
        if(d==0) return new { discriminant_sign=0,roots=new[]{-b/(2*a)} };
        double q=-.5*(b+Math.CopySign(Math.Sqrt(d),b));
        return new { discriminant_sign=1,roots=new[]{q/a,c/q}.OrderBy(x=>x).ToArray() };
    }
    private static double Geometric(double first,double ratio,int n) => ratio==1 ? first*n : first*(1-Math.Pow(ratio,n))/(1-ratio);
    private static string Factorial(int n)
    {
        RangeInt(n,0,500); BigInteger result=1; for(int i=2;i<=n;i++)result*=i; return result.ToString(CultureInfo.InvariantCulture);
    }
    private static string Combinations(int n,int k)
    {
        RangeInt(n,0,1000); RangeInt(k,0,n); k=Math.Min(k,n-k); BigInteger result=1;
        for(int i=1;i<=k;i++)result=result*(n-k+i)/i; return result.ToString(CultureInfo.InvariantCulture);
    }
    private static string Permutations(int n,int k)
    {
        RangeInt(n,0,1000); RangeInt(k,0,n); BigInteger result=1; for(int i=0;i<k;i++)result*=n-i; return result.ToString(CultureInfo.InvariantCulture);
    }
    private static bool IsPrime(int n)
    {
        if(n<2)return false; if(n%2==0)return n==2; for(int i=3;i<=n/i;i+=2)if(n%i==0)return false; return true;
    }
    private static int[] PrimeFactors(int n)
    {
        RangeInt(n,1,int.MaxValue); var result=new List<int>();
        for(int i=2;i<=n/i;i++)while(n%i==0){result.Add(i); n/=i;} if(n>1)result.Add(n); return result.ToArray();
    }
    private static double Dot(double[] x,double[] y) { EqualLength(x,y); return x.Zip(y,(v,w)=>v*w).Sum(); }
    private static double Cosine(double[] x,double[] y) => Dot(x,y)/Positive(Math.Sqrt(Dot(x,x))*Math.Sqrt(Dot(y,y)));
    private static object LinearSystem(JsonElement a)
    {
        double aa=N(a,"a"),b=N(a,"b"),c=N(a,"c"),d=N(a,"d"),e=N(a,"e"),f=N(a,"f");
        double det=Nonzero(aa*d-b*c); return new { x=(e*d-b*f)/det,y=(aa*f-e*c)/det };
    }
    private static double Bearing(JsonElement a)
    {
        double p1=InRange(N(a,"lat1"),-90,90)*Math.PI/180,p2=InRange(N(a,"lat2"),-90,90)*Math.PI/180;
        double l=(InRange(N(a,"lon2"),-180,180)-InRange(N(a,"lon1"),-180,180))*Math.PI/180;
        double y=Math.Sin(l)*Math.Cos(p2),x=Math.Cos(p1)*Math.Sin(p2)-Math.Sin(p1)*Math.Cos(p2)*Math.Cos(l);
        Require(Math.Abs(x)+Math.Abs(y)>1e-12,"相同或对跖点没有唯一初始方位角。"); return (Math.Atan2(y,x)*180/Math.PI+360)%360;
    }

    private static double Variance(double[] x,bool sample)
    {
        Require(!sample||x.Length>1,"样本方差至少需要两个数值。"); var mean=x.Average(); return x.Sum(v=>Sq(v-mean))/(x.Length-(sample?1:0));
    }
    private static double Quantile(double[] x,double p)
    {
        var sorted=x.OrderBy(v=>v).ToArray(); double i=p*(sorted.Length-1); int lo=(int)Math.Floor(i),hi=(int)Math.Ceiling(i);
        return sorted[lo]*(1-(i-lo))+sorted[hi]*(i-lo);
    }
    private static double Mad(double[] x) { var m=Quantile(x,.5); return Quantile(x.Select(v=>Math.Abs(v-m)).ToArray(),.5); }
    private static double TrimMean(double[] x,double fraction)
    {
        Require(fraction>=0&&fraction<.5,"fraction 取值为 [0,0.5)。"); int cut=(int)(fraction*x.Length);
        return x.OrderBy(v=>v).Skip(cut).Take(x.Length-2*cut).Average();
    }
    private static double Harmonic(double[] x) => x.Length/Positive(x.Sum(v=>1/Positive(v)));
    private static double[] ZScores(double[] x) { double mean=x.Average(),sd=Math.Sqrt(Variance(x,false)); return x.Select(v=>sd==0?0:(v-mean)/sd).ToArray(); }
    private static double[] MinMax(double[] x) { double min=x.Min(),max=x.Max(); return x.Select(v=>max==min?0:(v-min)/(max-min)).ToArray(); }
    private static double[] Cumulative(double[] x) { double total=0; return x.Select(v=>total+=v).ToArray(); }
    private static double[] Differences(double[] x) => x.Skip(1).Zip(x,(v,w)=>v-w).ToArray();
    private static double Covariance(double[] x,double[] y)
    {
        EqualLength(x,y); Require(x.Length>1,"样本协方差至少两组数据。"); double mx=x.Average(),my=y.Average(); return x.Zip(y,(v,w)=>(v-mx)*(w-my)).Sum()/(x.Length-1);
    }
    private static double Pearson(double[] x,double[] y) => Covariance(x,y)/Positive(Math.Sqrt(Variance(x,true))*Math.Sqrt(Variance(y,true)));
    private static double ErrorMetric(JsonElement a,bool square)
    {
        var x=Numbers(a,"actual");var y=Numbers(a,"predicted");EqualLength(x,y);
        return square?Math.Sqrt(x.Zip(y,(v,w)=>Sq(v-w)).Average()):x.Zip(y,(v,w)=>Math.Abs(v-w)).Average();
    }
    private static object Outliers(double[] x)
    {
        double q1=Quantile(x,.25),q3=Quantile(x,.75),lo=q1-1.5*(q3-q1),hi=q3+1.5*(q3-q1);
        return new { q1,q3,lower=lo,upper=hi,items=x.Select((v,i)=>new { index=i,value=v }).Where(v=>v.value<lo||v.value>hi).ToArray() };
    }
    private static double[] Smooth(double[] x,double alpha)
    {
        double current=x[0];return x.Select((v,i)=>i==0?current:(current=alpha*v+(1-alpha)*current)).ToArray();
    }
    private static double Loan(double principal,double annual,int months)
    {
        Nonnegative(principal);double rate=Nonnegative(annual)/12;
        return rate<1e-12?principal/months:principal*rate/(1-Math.Pow(1+rate,-months));
    }
    private static object Margins(double revenue,double cost)
    {
        Nonnegative(revenue);Nonnegative(cost);double gross=revenue-cost;
        return new { gross_profit=gross,gross_margin=revenue==0?(double?)null:gross/revenue,markup=cost==0?(double?)null:gross/cost };
    }
    private static object Tax(double gross,double rate) { double net=Nonnegative(gross)/(1+Nonnegative(rate));return new { net,tax=gross-net }; }
    private static double Npv(double[] flows,double rate)
    {
        Require(rate>-1,"折现率须大于 -1。");return flows.Select((v,i)=>v/Math.Pow(1+rate,i)).Sum();
    }
    private static object Electricity(JsonElement a)
    {
        double kwh=Nonnegative(N(a,"watts"))*Nonnegative(N(a,"hours"))/1000;return new { kwh,cost=kwh*Nonnegative(N(a,"price_per_kwh")) };
    }

    private static string RotateText(string text,int count)
    {
        int[] offsets=StringInfo.ParseCombiningCharacters(text);if(offsets.Length==0)return text;
        int i=(count%offsets.Length+offsets.Length)%offsets.Length;return text[offsets[i]..]+text[..offsets[i]];
    }
    private static string BeforeFirst(string text,string separator)
    {
        Require(separator.Length>0,"分隔符不能空。"); int i=text.IndexOf(separator,StringComparison.Ordinal);return i<0?text:text[..i];
    }
    private static string AfterLast(string text,string separator)
    {
        Require(separator.Length>0,"分隔符不能空。");int i=text.LastIndexOf(separator,StringComparison.Ordinal);return i<0?text:text[(i+separator.Length)..];
    }
    private static string[] SplitText(string text,string separator)
    {
        Require(separator.Length>0,"分隔符不能空。");var parts=text.Split(separator,StringSplitOptions.None);Require(parts.Length<=512,"结果超过 512 项。");return parts;
    }
    private static string RemovePrefix(string text,string prefix) => text.StartsWith(prefix,StringComparison.Ordinal)?text[prefix.Length..]:text;
    private static string RemoveSuffix(string text,string suffix) => text.EndsWith(suffix,StringComparison.Ordinal)?text[..(text.Length-suffix.Length)]:text;
    private static string StripDiacritics(string text)
    {
        var sb=new StringBuilder();foreach(var rune in text.Normalize(NormalizationForm.FormD).EnumerateRunes())
            if(Rune.GetUnicodeCategory(rune)!=UnicodeCategory.NonSpacingMark)sb.Append(rune.ToString());
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
    private static string[] IdentifierWords(string text)
    {
        // Bounded input; insert boundaries for fooBar and HTTPServer before splitting ASCII identifiers.
        var x=Regex.Replace(text,"([A-Z])([A-Z][a-z])","$1 $2",RegexOptions.NonBacktracking);
        x=Regex.Replace(x,"([a-z0-9])([A-Z])","$1 $2",RegexOptions.NonBacktracking);
        return Regex.Matches(x,"[A-Za-z0-9]+",RegexOptions.NonBacktracking).Select(m=>m.Value).ToArray();
    }
    private static string Capitalize(string x) => char.ToUpperInvariant(x[0])+x[1..].ToLowerInvariant();
    private static string CamelCase(string text) { var w=IdentifierWords(text); return w.Length==0?"":w[0].ToLowerInvariant()+string.Concat(w.Skip(1).Select(Capitalize)); }
    private static string MarkdownEscape(string text)
    {
        var b=new StringBuilder();foreach(var ch in text){if("\\`*_{}[]()#+-.!|>~".Contains(ch))b.Append('\\');b.Append(ch);}return b.ToString();
    }
    private static object TaskCounts(string text)
    {
        bool fence=false;string? marker=null;int completed=0,pending=0;
        foreach(var line in Lines(text))
        {
            var s=line.TrimStart();
            if(s.StartsWith("```",StringComparison.Ordinal)||s.StartsWith("~~~",StringComparison.Ordinal))
            { var m=s[..3]; if(!fence){fence=true;marker=m;}else if(m==marker){fence=false;marker=null;}continue; }
            if(fence)continue;
            var match=Regex.Match(s,@"^(?:[-+*]|\d+[.)])\s+\[([ xX])\](?:\s|$)",RegexOptions.NonBacktracking);
            if(match.Success){if(match.Groups[1].Value==" ")pending++;else completed++;}
        }
        return new { completed,pending,total=completed+pending };
    }
    private static string MarkdownTable(JsonElement a)
    {
        var rows=Items(a,"rows").Select(x=>ArrayItems(x).Select(StringValue).ToArray()).ToArray();
        Require(rows.Length>0&&(rows[0].Length is >0 and <=64)&&rows.All(x=>x.Length==rows[0].Length),"需要非空等宽表格（最多 64 列）。");
        string Row(IEnumerable<string> cells)=>"| "+string.Join(" | ",cells.Select(c=>c.Replace("\\","\\\\").Replace("|","\\|").ReplaceLineEndings(" ")))+" |";
        var lines=new List<string>{Row(rows[0]),Row(Enumerable.Repeat("---",rows[0].Length))};lines.AddRange(rows.Skip(1).Select(Row));return string.Join("\n",lines);
    }

    private static JsonElement[][] Zip(JsonElement a)
    {
        var x=Items(a,"left");var y=Items(a,"right");EqualLength(x,y);return x.Zip(y,(v,w)=>new[]{v,w}).ToArray();
    }
    private static JsonElement[] FlattenOne(JsonElement a)
    {
        var result=new List<JsonElement>();foreach(var v in Items(a,"items"))
        { if(v.ValueKind==JsonValueKind.Array)result.AddRange(ArrayItems(v));else result.Add(v);Require(result.Count<=512,"展开超过 512 项。"); }
        return result.ToArray();
    }
    private static JsonElement Scalar(JsonElement x) => x.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null
        ? x:throw new ArgumentException("需要 JSON 标量值。");
    private static JsonElement[] Scalars(JsonElement a,string key)=>Items(a,key).Select(Scalar).ToArray();
    private static JsonElement[] SetOperation(JsonElement a,bool intersection)
    {
        var right=Scalars(a,"right").Select(x=>x.GetRawText()).ToHashSet(StringComparer.Ordinal);
        return Scalars(a,"left").Where(x=>right.Contains(x.GetRawText())==intersection).DistinctBy(x=>x.GetRawText()).ToArray();
    }
    private static Dictionary<string,JsonElement> ObjectFields(JsonElement x)
    {
        Require(x.ValueKind==JsonValueKind.Object,"需要 JSON 对象。");
        var fields=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
        foreach(var v in x.EnumerateObject()){Require(fields.Count<512,"对象最多 512 个字段。");Require(fields.TryAdd(v.Name,v.Value),"对象含重复字段。");}
        return fields;
    }
    private static object SelectColumns(JsonElement a)
    {
        var columns=Strings(a,"columns").ToHashSet(StringComparer.Ordinal);
        return Items(a,"records").Select(x=>ObjectFields(x).Where(v=>columns.Contains(v.Key)).ToDictionary(v=>v.Key,v=>v.Value,StringComparer.Ordinal)).ToArray();
    }
    private static object FilterRecords(JsonElement a)
    {
        string field=T(a,"field");using var doc=JsonDocument.Parse(T(a,"value_json"));var value=Scalar(doc.RootElement).GetRawText();
        return Items(a,"records").Where(x=>ObjectFields(x).TryGetValue(field,out var v)&&Scalar(v).GetRawText()==value).ToArray();
    }
    private static object GroupRecords(JsonElement a)
    {
        string field=T(a,"field");return Items(a,"records").Select(x=>Scalar(ObjectFields(x).TryGetValue(field,out var v)?v:throw new ArgumentException("缺少分组字段。")))
            .GroupBy(x=>x.GetRawText()).Select(g=>new { value=g.First(),count=g.Count() }).ToArray();
    }
    private static object SelectObject(JsonElement a,bool keep)
    {
        var fields=Strings(a,"fields").ToHashSet(StringComparer.Ordinal);return ObjectFields(a.GetProperty("value")).Where(x=>fields.Contains(x.Key)==keep).ToDictionary(x=>x.Key,x=>x.Value,StringComparer.Ordinal);
    }
    private static object RenameField(JsonElement a)
    {
        var obj=ObjectFields(a.GetProperty("value"));string old=T(a,"old"),next=T(a,"new");
        Require(obj.ContainsKey(old),"字段不存在。");if(old==next)return obj;Require(!obj.ContainsKey(next),"目标字段已存在。");obj[next]=obj[old];obj.Remove(old);return obj;
    }
    private static object MergeObjects(JsonElement a)
    {
        var obj=ObjectFields(a.GetProperty("left"));foreach(var v in ObjectFields(a.GetProperty("right")))obj[v.Key]=v.Value;return obj;
    }
    private static JsonElement[][] Matrix(JsonElement a)
    {
        var rows=Items(a,"rows").Select(ArrayItems).ToArray();Require(rows.Length>0&&rows[0].Length>0&&rows.All(x=>x.Length==rows[0].Length),"需要非空等宽矩阵。");
        Require((long)rows.Length*rows[0].Length<=4096,"矩阵最多 4096 项。");return rows;
    }
    private static object Transpose(JsonElement a){var x=Matrix(a);return Enumerable.Range(0,x[0].Length).Select(i=>x.Select(r=>r[i]).ToArray()).ToArray();}
    private static object Diagonal(JsonElement a){var x=Matrix(a);Require(x.Length==x[0].Length,"需要方阵。");return x.Select((r,i)=>r[i]).ToArray();}

    private static DateOnly Date(JsonElement a,string key)=>DateOnly.TryParseExact(T(a,key),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var result)?result:throw new ArgumentException("日期格式为 yyyy-MM-dd。");
    private static string D(DateOnly date)=>date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    private static string MonthEnd(DateOnly date)=>D(new DateOnly(date.Year,date.Month,DateTime.DaysInMonth(date.Year,date.Month)));
    private static bool Weekday(DateOnly day)=>day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
    private static int BusinessDays(DateOnly start,DateOnly end)
    {
        int span=end.DayNumber-start.DayNumber+1;Require(span>0,"结束日期不能早于起始日期。");int result=span/7*5;
        for(int i=0;i<span%7;i++)if(Weekday(start.AddDays(i)))result++;return result;
    }
    private static DateOnly AddWeekdays(DateOnly date,int days)
    {
        RangeInt(days,-100000,100000);int sign=Math.Sign(days),n=Math.Abs(days);
        while(n>0){date=date.AddDays(sign);if(Weekday(date))n--; }return date;
    }
    private static string[] ListDates(DateOnly start,DateOnly end,bool weekdays)
    {
        int span=end.DayNumber-start.DayNumber+1;RangeInt(span,1,366);return Enumerable.Range(0,span).Select(start.AddDays).Where(d=>!weekdays||Weekday(d)).Select(D).ToArray();
    }
    private static int Age(DateOnly birth,DateOnly reference)
    {
        Require(reference>=birth,"参考日期不能早于出生日期。");int years=reference.Year-birth.Year;return reference<birth.AddYears(years)?years-1:years;
    }
    private static long Hms(JsonElement a)=>(long)Count(a,"hours",int.MaxValue,true)*3600+RangeInt(I(a,"minutes"),0,59)*60+RangeInt(I(a,"seconds"),0,59);
    private static object SecondsHms(int seconds){RangeInt(seconds,0,int.MaxValue);return new { hours=seconds/3600,minutes=seconds/60%60,seconds=seconds%60 };}
    private static string OffsetTime(JsonElement a)
    {
        string t=T(a,"timestamp");Require(Regex.IsMatch(t,@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})$",RegexOptions.NonBacktracking),"使用带 Z 或 ±HH:mm 的 ISO 时间。");
        Require(DateTimeOffset.TryParse(t,CultureInfo.InvariantCulture,DateTimeStyles.None,out var time),"时间无效。");
        return time.ToOffset(TimeSpan.FromMinutes(RangeInt(I(a,"offset_minutes"),-840,840))).ToString("o",CultureInfo.InvariantCulture);
    }

    private static int FloorDiv(int n,int d)=>n/d-(n%d<0?1:0);
    private static int Mod(int n,int d)=>(n%d+d)%d;
    private static object ChunkCoordinates(int x,int z)=>new { chunk_x=FloorDiv(x,16),chunk_z=FloorDiv(z,16),local_x=Mod(x,16),local_z=Mod(z,16) };
    private static object ChunkBounds(int x,int z)=>new { min_x=16L*x,max_x=16L*x+15,min_z=16L*z,max_z=16L*z+15 };
    private static object RegionCoordinates(int x,int z)
    {int rx=FloorDiv(x,32),rz=FloorDiv(z,32);return new { region_x=rx,region_z=rz,filename=$"r.{rx}.{rz}.mca",local_chunk_x=Mod(x,32),local_chunk_z=Mod(z,32) };}
    private static string BlockVolume(JsonElement a,bool hollow)
    {
        BigInteger x=Math.Abs((long)I(a,"x1")-I(a,"x2"))+1,y=Math.Abs((long)I(a,"y1")-I(a,"y2"))+1,z=Math.Abs((long)I(a,"z1")-I(a,"z2"))+1;
        var n=x*y*z;if(hollow)n-=BigInteger.Max(0,x-2)*BigInteger.Max(0,y-2)*BigInteger.Max(0,z-2);return n.ToString(CultureInfo.InvariantCulture);
    }
    private static object Stacks(JsonElement a)
    {int count=Count(a,"count",int.MaxValue,true),size=Count(a,"stack_size",int.MaxValue);return new { full_stacks=count/size,remainder=count%size,slots=(count+(long)size-1)/size };}
    private static long Capacity(JsonElement a)=>checked((long)Count(a,"containers",100000,true)*Count(a,"slots",100000)*Count(a,"stack_size",100000));
    private static object Batches(JsonElement a)
    {int count=Count(a,"needed",int.MaxValue,true),size=Count(a,"output_per_craft",int.MaxValue);long batches=(count+(long)size-1)/size;return new { batches,output=batches*size,extra=batches*size-count };}
    private static string McTime(int ticks){RangeInt(ticks,0,23999);int minutes=(ticks*60/1000+360)%1440;return $"{minutes/60:D2}:{minutes%60:D2}";}
    private static long XpTotal(int level)
    {
        long l=RangeInt(level,0,1000000);return l<=16?l*l+6*l:l<=31?(5*l*l-81*l+720)/2:(9*l*l-325*l+4440)/2;
    }
    private static object XpLevel(int xp)
    {
        RangeInt(xp,0,int.MaxValue);int lo=0,hi=1000000;
        while(lo<hi){int mid=lo+(hi-lo+1)/2;if(XpTotal(mid)<=xp)lo=mid;else hi=mid-1;}
        return new { level=lo,xp_in_level=xp-XpTotal(lo),xp_to_next=XpTotal(lo+1)-xp };
    }

    private static uint Ipv4(string ip)
    {
        var parts=ip.Split('.');Require(parts.Length==4,"IPv4 需要 4 个十进制字段。");uint result=0;
        foreach(var p in parts){if(p.Length==0||p.Length>3||!p.All(char.IsAsciiDigit)||!byte.TryParse(p,NumberStyles.None,CultureInfo.InvariantCulture,out var b))throw new ArgumentException("IPv4 字段无效。");result=(result<<8)|b;}return result;
    }
    private static string UintIp(double value)
    {
        Require(value>=0&&value<=uint.MaxValue&&value==Math.Truncate(value),"需无符号 32 位整数。");return FormatIp((uint)value);
    }
    private static string FormatIp(uint value)=>$"{value>>24}.{(value>>16)&255}.{(value>>8)&255}.{value&255}";
    private static (uint network,uint mask,int prefix) ParseCidr(string cidr)
    {
        var p=cidr.Split('/');if(p.Length!=2||!int.TryParse(p[1],NumberStyles.None,CultureInfo.InvariantCulture,out int bits)||bits is <0 or >32)throw new ArgumentException("CIDR 格式无效。");
        uint mask=bits==0?0:uint.MaxValue<<(32-bits);return (Ipv4(p[0])&mask,mask,bits);
    }
    private static object Subnet(string cidr)
    {
        var (network,mask,prefix)=ParseCidr(cidr);uint broadcast=network|~mask;long total=1L<<(32-prefix);
        return new { network=FormatIp(network),broadcast=FormatIp(broadcast),mask=FormatIp(mask),prefix,total_addresses=total,conventional_usable_hosts=prefix>=31?total:total-2 };
    }
    private static bool SubnetContains(string ip,string cidr){var (network,mask,_)=ParseCidr(cidr);return (Ipv4(ip)&mask)==network;}
    private static string CanonicalV6(string ip)=>IPAddress.TryParse(ip,out var a)&&a.AddressFamily==AddressFamily.InterNetworkV6?a.ToString():throw new ArgumentException("IPv6 地址无效。");
    private static object UriParts(string value)
    {
        if(!Uri.TryCreate(value,UriKind.Absolute,out var uri))throw new ArgumentException("绝对 URI 无效。");
        return new { scheme=uri.Scheme,host=uri.Host,port=uri.Port,path=uri.AbsolutePath,query=uri.Query,fragment=uri.Fragment };
    }
    private static object QueryPairs(string value)
    {
        if(value.StartsWith('?'))value=value[1..];if(value.Length==0)return Array.Empty<object>();var parts=value.Split('&');Require(parts.Length<=512,"查询参数超过 512 项。");
        return parts.Select(p=>{int i=p.IndexOf('=');return new { key=WebUtility.UrlDecode(i<0?p:p[..i]),value=WebUtility.UrlDecode(i<0?"":p[(i+1)..]) };}).ToArray();
    }
    private static string QueryEncode(JsonElement a)=>string.Join("&",ObjectFields(a.GetProperty("values")).Select(v=>WebUtility.UrlEncode(v.Key)+"="+WebUtility.UrlEncode(StringValue(v.Value))));
    private static object GuidFormats(string value){if(!Guid.TryParse(value,out var guid))throw new ArgumentException("GUID 无效。");return new { canonical=guid.ToString("D"),compact=guid.ToString("N") };}
    private static object HttpStatus(int code)
    {RangeInt(code,100,599);return new { code,category=(code/100) switch {1=>"informational",2=>"success",3=>"redirection",4=>"client_error",_=>"server_error"} };}
}
